using System.Globalization;
using System.Net.Mail;
using System.Text;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Application;

/// <summary>Pure scoped matching. Inputs come from trusted sealed-source, link and outcome readers;
/// an evidence export by itself is never authoritative target readback. No link is created or changed here.
/// Bundle-level duplicate grouping and enrollment parent proof remain separate gates.</summary>
public static class IdentityMatcher
{
    public static IdentityMatchDecision Match(IdentityMatchRequest request)
    {
        var scope = request.Scope;
        var row = request.Row;
        IdentityMatchDecision Result(IdentityDisposition disposition, string reason, TargetIdentityCandidate? target = null) =>
            new(disposition, reason, scope, row.ExternalId, row.RowNumber, row.Hash, row.NaturalIdentity, request.Policy, target);
        IdentityMatchDecision Hold(string reason) => Result(IdentityDisposition.Held, reason);
        IdentityMatchDecision Conflict(string reason) => Result(IdentityDisposition.Conflict, reason);

        if (!IdentityOwnershipSafety.ValidPolicyPin(request.Policy))
            return Hold("policy_pin_unverified");
        if (!IdentityOwnershipSafety.ValidScope(scope))
            return Hold("invalid_source_scope");
        if (scope.SourceSystem is not ("LegacyTms" or "LegacyLms"))
            return Hold("source_not_writable");
        if (!IdentityOwnershipSafety.ValidRow(scope.EntityKind, row))
            return Hold("invalid_source_identity");
        var query = new TargetIdentityScope(scope.TenantId, scope.NamespaceId, scope.EntityKind, row.NaturalIdentity!);
        if (request.PriorOwner.Query != query)
            return Hold("owner_evidence_scope_mismatch");
        if (request.PriorOwner.State != IdentityOwnerState.Clear)
            return Hold("unresolved_identity_owner");

        var link = request.Link;
        if (link.Query != scope || link.SourceExternalId != row.ExternalId ||
            link.QueriedNaturalIdentity != row.NaturalIdentity)
            return Hold("link_evidence_scope_mismatch");
        if (link.HoldReason is not null || link.State is not (LinkEvidenceState.Absent or LinkEvidenceState.Present) ||
            (link.State == LinkEvidenceState.Absent) != (link.Link is null))
            return Hold("link_evidence_unavailable");
        var established = link.Link;
        if (established is not null &&
            (established.TenantId != scope.TenantId || established.NamespaceId != scope.NamespaceId ||
             established.EntityKind != scope.EntityKind || established.SourceConnectionId != scope.SourceConnectionId ||
             established.SourceExternalId != row.ExternalId || established.Identity != row.NaturalIdentity ||
             established.ItemId == Guid.Empty || !IdentityOwnershipSafety.ValidTargetId(established.TargetId) ||
             established.TargetVersion <= 0))
            return Conflict("established_link_conflict");

        var readback = request.Readback;
        if (readback.Query != query)
            return Hold("target_readback_scope_mismatch");
        if (readback.State is not (TargetReadbackState.Present or TargetReadbackState.Absent) ||
            !readback.VerifiedAtRead || readback.Records is null)
            return Hold("target_readback_unproven");
        foreach (var candidate in readback.Records)
        {
            if (candidate is null || candidate.Scope is null ||
                candidate.Scope.TenantId != scope.TenantId || candidate.Scope.NamespaceId != scope.NamespaceId ||
                candidate.Scope.EntityKind != scope.EntityKind)
                return Hold("target_candidate_scope_mismatch");
            if (!IdentityOwnershipSafety.ValidCanonicalIdentity(scope.EntityKind, candidate.Scope.NaturalIdentity) ||
                !IdentityOwnershipSafety.ValidTargetId(candidate.TargetId) || candidate.TargetVersion <= 0)
                return Hold("target_candidate_unproven");
        }

        var exact = readback.Records.Where(x => x.Scope.NaturalIdentity == query.NaturalIdentity).ToArray();
        if (exact.Length > 1)
            return Conflict("multiple_canonical_targets");
        // A target ID must not be presented as two different canonical identities.
        if (readback.Records.GroupBy(x => x.TargetId, StringComparer.Ordinal)
            .Any(g => g.Select(x => x.Scope.NaturalIdentity).Distinct(StringComparer.Ordinal).Skip(1).Any()))
            return Conflict("target_id_identity_conflict");
        if ((readback.State == TargetReadbackState.Present) != (exact.Length == 1))
            return Hold("target_readback_inconsistent");

        if (established is not null)
        {
            if (exact.Length == 0)
                return Hold("established_link_unproven");
            if (exact[0].TargetId != established.TargetId)
                return Conflict("established_link_conflict");
            // Both are observations in the target CAS domain, not source authority revisions.
            // Never substitute the historical value for a current precondition.
            if (exact[0].TargetVersion < established.TargetVersion)
                return Hold("established_link_unproven");
            return Result(IdentityDisposition.MatchedExisting, "established_link_match", exact[0]);
        }

        if (scope.EntityKind == EntityKind.Learner)
        {
            var name = IdentityOwnershipSafety.NormalizeName(IdentityOwnershipSafety.Cell(row, "legal_name"));
            if (exact.Length == 1)
            {
                var targetName = IdentityOwnershipSafety.NormalizeName(exact[0].LegalName);
                if (name is null || targetName is null || !string.Equals(name, targetName, StringComparison.OrdinalIgnoreCase))
                    return Conflict("learner_name_conflict");
            }
            else
            {
                var email = IdentityOwnershipSafety.Cell(row, "usr_mail")?.Trim();
                if (readback.Records.Any(candidate =>
                    (name is not null && string.Equals(name, IdentityOwnershipSafety.NormalizeName(candidate.LegalName),
                        StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(email) && string.Equals(email, candidate.LoginEmail?.Trim(),
                        StringComparison.OrdinalIgnoreCase))))
                    return Hold("similarity_requires_review");
            }
        }

        return exact.Length == 1
            ? Result(IdentityDisposition.MatchedExisting, "unique_canonical_match", exact[0])
            : Result(IdentityDisposition.CreateCandidate, "canonical_absence_candidate");
    }
}

/// <summary>Fictional Meridian rule allowlist only. Real or undefined authority, unsupported operations,
/// clear/merge/deactivate, and login-email differences stay held. No dispatch, mutation, or policy publication.
/// Source versions compare only inside one verified authority lineage; target CAS is used only to bind evidence.</summary>
public static class FieldOwnershipEvaluator
{
    public static FieldOwnershipDecision Evaluate(FieldOwnershipRequest request)
    {
        var identity = request.Identity;
        var source = identity.Source;
        var row = request.Row;
        var proposed = request.Proposed;
        var target = request.Target;
        var field = proposed.TargetField;

        FieldOwnershipDecision Result(FieldDisposition disposition, string reason, object? value = null) =>
            new(field, disposition, reason, identity.Policy, row.Hash, disposition == FieldDisposition.UseSource ? value : null);
        FieldOwnershipDecision Hold(string reason) => Result(FieldDisposition.HoldConflict, reason);
        FieldOwnershipDecision Risk(string reason) => Result(FieldDisposition.HoldRisk, reason);
        FieldOwnershipDecision Retain(string reason) => Result(FieldDisposition.RetainTarget, reason);

        if (!identity.IsCandidate || !IdentityOwnershipSafety.ValidPolicyPin(identity.Policy) ||
            !IdentityOwnershipSafety.ValidScope(source) || !IdentityOwnershipSafety.ValidRow(source.EntityKind, row) ||
            row.RowNumber != identity.SourceRowNumber || row.Hash != identity.SourceRowHash ||
            row.ExternalId != identity.SourceExternalId || row.NaturalIdentity != identity.NaturalIdentity)
            return Hold("identity_or_source_pin_unproven");
        if (source.SourceSystem is not ("LegacyTms" or "LegacyLms"))
            return Hold("source_not_writable");

        var scope = new TargetIdentityScope(source.TenantId, source.NamespaceId, source.EntityKind, row.NaturalIdentity!);
        var creating = identity.Disposition == IdentityDisposition.CreateCandidate;
        if (creating)
        {
            if (identity.Target is not null || target is not null)
                return Hold("target_field_evidence_mismatch");
        }
        else
        {
            if (target is null || identity.Target is not { } match || target.Scope != scope || match.Scope != scope ||
                !IdentityOwnershipSafety.ValidTargetId(target.TargetId) || target.TargetId != match.TargetId ||
                target.TargetVersion <= 0 || target.TargetVersion != match.TargetVersion ||
                target.TargetField != field || !Enum.IsDefined(target.Presence) ||
                ((target.Presence == SourceValueKind.Value) != (target.Value is not null)))
                return Hold("target_field_evidence_mismatch");
        }

        if (request.Action != RequestedFieldAction.Set)
            return Risk("unsupported_high_risk_action");
        var rule = Rule(source.EntityKind, field);
        if (rule == FieldRule.Unsupported)
            return Hold("field_ownership_undefined");
        if (rule == FieldRule.TargetOwned)
            return Retain("target_owned");
        if (!Enum.IsDefined(proposed.Presence))
            return Hold("invalid_typed_value");

        if (rule == FieldRule.Metadata)
        {
            // The wire's sourceVersion is assembled separately from the verified pinned source row.
            // A generic mapping may not treat the metadata field as an owned target property.
            if (proposed.Succeeded && proposed.Presence == SourceValueKind.Value &&
                proposed.Value is long version && version == row.SourceVersion &&
                VerifiedIncomingRevision(request))
                return Retain("source_version_metadata_only");
            return Hold("source_version_unproven");
        }

        // The V2 learner simulator still protects loginEmail. Even the owning LMS cannot change it here.
        if (rule == FieldRule.HighRiskEmail)
        {
            if (!creating && source.SourceSystem == "LegacyLms" &&
                proposed.Succeeded && proposed.Presence == SourceValueKind.Value &&
                ValidValue(field, proposed.Value) && target!.Presence == SourceValueKind.Value &&
                Equals(proposed.Value, target.Value))
                return Result(FieldDisposition.Unchanged, "unchanged");
            if (!creating && proposed.Presence != SourceValueKind.Value && proposed.Succeeded)
                return Retain("no_clear_from_absent_source");
            return Risk("login_email_change_held");
        }

        // All remaining allowlisted fields are TMS-owned, not writable from a LegacyLms or TargetExport row.
        if (source.SourceSystem != "LegacyTms")
            return Hold("field_authority_mismatch");

        if (proposed.Presence != SourceValueKind.Value)
        {
            if (proposed.Value is not null || (!proposed.Succeeded && proposed.Problem != "required_value_unavailable"))
                return Hold("invalid_typed_value");
            if (creating || target!.Presence != SourceValueKind.Value || !ValidValue(field, target.Value))
                return Hold("required_value_unavailable");
            return Retain("no_clear_from_absent_source");
        }
        if (!proposed.Succeeded || !ValidValue(field, proposed.Value))
            return Hold("invalid_typed_value");
        if (!creating && target!.Presence == SourceValueKind.Value && !ValidValue(field, target.Value))
            return Hold("target_value_unproven");

        // Natural-key components must agree with the already projected immutable source row.
        // Do not calculate new course/enrollment digests or silently retarget a transformed key.
        if (rule == FieldRule.Identity && !MatchesProjectedComponent(field, proposed.Value!, row))
            return Hold("natural_key_change");

        if (field == "enrollmentStatus")
        {
            if (!VerifiedProgress(request.Progress, scope, (string)proposed.Value!))
                return Hold("mandatory_progress_disagrees_or_unproven");
            if (!creating && target!.Presence == SourceValueKind.Value &&
                EnrollmentRank((string)target.Value!) > EnrollmentRank((string)proposed.Value!))
                return Risk("enrollment_regression_held");
        }

        if (!creating && target!.Presence == SourceValueKind.Value && Equals(proposed.Value, target.Value))
            return Result(FieldDisposition.Unchanged, "unchanged");

        if (field == "status" && (string)proposed.Value! == "Inactive")
            return Risk("deactivation_held");
        if (!creating && rule == FieldRule.Identity)
            return Hold("natural_key_change");

        if (!VerifiedIncomingRevision(request))
            return Hold("source_version_unproven");
        if (!creating)
        {
            var prior = target!.PriorAuthorityRevision;
            var incoming = request.SourceRevision!;
            // Explicitly not comparing with TargetVersion. Equal, older, missing or different authority
            // domains do not prove that overwriting a different field is safe.
            if (prior is null || !prior.Verified || prior.Domain != incoming.Domain ||
                prior.SourceRevision is not > 0 || prior.SourceRevision >= incoming.SourceRevision)
                return Hold("authority_versions_incomparable_or_not_newer");
        }

        return Result(FieldDisposition.UseSource, creating ? "verified_source_create_candidate" : "newer_authority_candidate",
            proposed.Value);
    }

    private enum FieldRule { Unsupported, TargetOwned, HighRiskEmail, Identity, Tms, Metadata }

    private static FieldRule Rule(EntityKind kind, string field) => (kind, field) switch
    {
        (EntityKind.Learner, "displayName" or "language" or "preferences") => FieldRule.TargetOwned,
        (EntityKind.Learner, "loginEmail") => FieldRule.HighRiskEmail,
        (EntityKind.Learner, "employeeNumber") => FieldRule.Identity,
        (EntityKind.Learner, "legalName" or "status") => FieldRule.Tms,
        (EntityKind.Course, "courseCode" or "courseRevision") => FieldRule.Identity,
        (EntityKind.Course, "title") => FieldRule.Tms,
        (EntityKind.Enrollment, "sessionStartDate") => FieldRule.Identity,
        (EntityKind.Enrollment, "enrollmentStatus") => FieldRule.Tms,
        (_, "sourceVersion") when Enum.IsDefined(kind) => FieldRule.Metadata,
        // No fictional owner rule for hireDate or other optional fields; enrollment parent references
        // are resolved by the dependency graph, not fabricated by a scalar mapping.
        _ => FieldRule.Unsupported
    };

    private static bool ValidValue(string field, object? value) => field switch
    {
        "employeeNumber" or "courseCode" or "courseRevision" =>
            value is string token && IdentityOwnershipSafety.NormalizeToken(token) is not null,
        "legalName" => value is string name && IdentityOwnershipSafety.NormalizeName(name) is not null,
        "title" => value is string title && title.Length <= 512 && !string.IsNullOrWhiteSpace(title) && !title.Contains('\0'),
        "status" => value is "Active" or "Inactive" or "On leave",
        "sessionStartDate" => value is string date && IdentityOwnershipSafety.ValidDate(date),
        "enrollmentStatus" => value is "Enrolled" or "InProgress" or "Completed",
        "loginEmail" => value is string text && text.Length <= 512 &&
            MailAddress.TryCreate(text, out var address) && address.Address == text,
        _ => false
    };

    private static bool MatchesProjectedComponent(string field, object value, SourceRecordRef row) => field switch
    {
        "employeeNumber" => value is string employee && IdentityOwnershipSafety.NormalizeToken(employee) == row.NaturalIdentity,
        "courseCode" => value is string code &&
            IdentityOwnershipSafety.NormalizeToken(code) == IdentityOwnershipSafety.NormalizeToken(IdentityOwnershipSafety.Cell(row, "course_code")),
        "courseRevision" => value is string revision &&
            IdentityOwnershipSafety.NormalizeToken(revision) == IdentityOwnershipSafety.NormalizeToken(IdentityOwnershipSafety.Cell(row, "course_revision")),
        "sessionStartDate" => value is string date && date == IdentityOwnershipSafety.Cell(row, "session_start_date"),
        _ => false
    };

    private static bool VerifiedIncomingRevision(FieldOwnershipRequest request)
    {
        var source = request.Identity.Source;
        return request.SourceRevision is { Verified: true, SourceRevision: > 0, Domain: { } domain } revision &&
            revision.SourceRevision == request.Row.SourceVersion &&
            domain.TenantId == source.TenantId && domain.AuthoritySystem == source.SourceSystem && domain.SourceConnectionId == source.SourceConnectionId &&
            domain.EntityKind == source.EntityKind && domain.SourceExternalId == request.Row.ExternalId &&
            IdentityOwnershipSafety.ValidRevisionContract(domain.RevisionContract);
    }

    private static bool VerifiedProgress(EnrollmentProgressEvidence? evidence, TargetIdentityScope scope, string status) =>
        evidence is { Verified: true, SourceSystem: "LegacyLms" } &&
        evidence.Scope == scope && evidence.SourceConnectionId != Guid.Empty &&
        IdentityOwnershipSafety.ValidDigest(evidence.EvidenceDigest) &&
        (status, evidence.State) is ("Enrolled", EnrollmentProgressState.NotStarted) or
            ("InProgress", EnrollmentProgressState.InProgress) or
            ("Completed", EnrollmentProgressState.MandatoryCompleted);

    private static int EnrollmentRank(string status) => status switch
    {
        "Enrolled" => 1,
        "InProgress" => 2,
        "Completed" => 3,
        _ => 0
    };
}

internal static class IdentityOwnershipSafety
{
    public static bool ValidPolicyPin(PolicyRevisionRef pin) =>
        pin.RevisionId != Guid.Empty && pin.Revision > 0 && ValidDigest(pin.Digest);

    public static bool ValidScope(IdentitySourceScope scope) => scope.TenantId != Guid.Empty &&
        scope.NamespaceId != Guid.Empty && scope.SourceConnectionId != Guid.Empty && Enum.IsDefined(scope.EntityKind);

    public static bool ValidRow(EntityKind kind, SourceRecordRef row) =>
        row.IdentityProblem is null && row.RowNumber > 0 && ValidDigest(row.Hash) &&
        ValidToken(row.ExternalId) && ValidCanonicalIdentity(kind, row.NaturalIdentity);

    public static bool ValidDigest(string? digest) =>
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);

    public static bool ValidCanonicalIdentity(EntityKind kind, string? identity) => kind switch
    {
        EntityKind.Learner => ValidToken(identity) && identity!.All(c => !char.IsAsciiLetterLower(c)),
        EntityKind.Course or EntityKind.Enrollment => ValidDigest(identity) && identity!.All(c => !char.IsAsciiLetterLower(c)),
        _ => false
    };

    public static bool ValidTargetId(string? targetId) =>
        targetId is { Length: >= 1 and <= 256 } && !string.IsNullOrWhiteSpace(targetId) && !targetId.Any(char.IsControl);

    public static bool ValidRevisionContract(string? revisionContract) => ValidToken(revisionContract);

    private static bool ValidToken(string? value) => value is { Length: >= 1 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static string? NormalizeToken(string? raw)
    {
        var value = raw?.Trim();
        return ValidToken(value) ? value!.ToUpperInvariant() : null;
    }

    public static string? NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 512 || raw.Any(char.IsControl))
            return null;
        try
        {
            return raw.Trim().Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string? Cell(SourceRecordRef row, string key) =>
        row.Field(key) is { Kind: SourceValueKind.Value } value ? value.Text : null;

    public static bool ValidDate(string date) => date.Length == 10 &&
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) &&
        parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == date;
}
