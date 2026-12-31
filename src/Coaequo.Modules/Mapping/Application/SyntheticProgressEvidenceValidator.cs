using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;

namespace Coaequo.Modules.Mapping.Application;

/// <summary>Bounded, read-only synthetic curriculum progress proof. The server supplies exact current sealed evidence
/// member/query observations; this pure helper never accepts client proof assertions, performs I/O, or writes progress.
/// Validation must obtain complete current evidence under its source/policy admission guards and recheck before later gates.</summary>
internal static class SyntheticProgressEvidenceValidator
{
    public const string Contract = "synthetic-mandatory-v1";
    private const string CourseCode = "000042";
    private const string CourseRevision = "02";
    private const string Projection = "typed-csv-v1";
    private static readonly (string Module, string StateColumn, string VersionColumn)[] Required =
    [
        ("Intro", "intro_state", "intro_version"),
        ("Assessment", "assessment_state", "assessment_version")
    ];
    private static readonly string[] MandatoryColumns =
    [
        "lms_id","emp_no","course_code","course_revision","session_start_date","enrollment_status","source_version",
        "progress_contract","intro_state","intro_version","assessment_state","assessment_version"
    ];

    public static SyntheticProgressEvidenceDecision Evaluate(SyntheticProgressEvidenceRequest request)
    {
        static SyntheticProgressEvidenceDecision Hold(string reason) => new(reason);
        var enrollment = request.EnrollmentRow;
        var source = request.EnrollmentSource;
        if (source.TenantId == Guid.Empty || source.NamespaceId == Guid.Empty || source.SourceConnectionId == Guid.Empty ||
            source.EntityKind != EntityKind.Enrollment || source.SourceSystem != "LegacyTms" ||
            !ValidRow(enrollment, "LegacyTms"))
            return Hold("enrollment_source_unproven");

        var policy = request.CurrentPolicy;
        if (policy.TenantId != source.TenantId || !policy.IsVerified ||
            policy.PolicyContract != BusinessPolicyRevision.SyntheticContract || policy.Pin != request.Policy)
            return Hold("progress_policy_unproven");

        if (!ExactParents(enrollment, "LegacyTms", request.LearnerIdentity, request.CourseIdentity))
            return Hold("progress_parent_identity_conflict");
        if (!KnownCurriculum(enrollment))
            return Hold("progress_curriculum_unknown");
        if (Cell(enrollment, "enrollment_status") != "Completed")
            return Hold("progress_completion_not_requested");

        var query = new TargetIdentityScope(source.TenantId, source.NamespaceId, EntityKind.Enrollment, enrollment.NaturalIdentity!);
        var members = request.Members;
        var reads = request.Reads;
        if (members.Count == 0 || reads.Count != members.Count)
            return Hold("progress_evidence_member_missing");
        if (members.Select(m => m.MemberId).Distinct().Count() != members.Count ||
            members.Select(m => m.SnapshotId).Distinct().Count() != members.Count ||
            reads.Select(r => r.MemberId).Distinct().Count() != reads.Count)
            return Hold("progress_evidence_member_duplicate");

        var matches = new List<(LmsEvidenceMemberPin Pin, SourceRecordRef Row)>();
        foreach (var member in members)
        {
            if (member.TenantId != query.TenantId || member.NamespaceId != query.NamespaceId ||
                member.MemberId == Guid.Empty || member.SourceConnectionId == Guid.Empty ||
                member.DatasetId == Guid.Empty || member.SnapshotId == Guid.Empty ||
                member.SourceConnectionId == source.SourceConnectionId ||
                member.SchemaVersion <= 0 || member.SnapshotVersion <= 0 ||
                member.ParserVersion != CsvStream.ParserVersion || member.ProjectionRevision != Projection ||
                !IdentityOwnershipSafety.ValidDigest(member.ContentHash) || !IdentityOwnershipSafety.ValidDigest(member.SchemaDigest))
                return Hold("progress_member_scope_or_pin_invalid");

            var observation = reads.SingleOrDefault(read => read.MemberId == member.MemberId);
            if (observation is null)
                return Hold("progress_evidence_member_missing");
            if (observation.Query != query || observation.State != LmsEvidenceReadState.CurrentSealedComplete)
                return Hold("progress_read_scope_or_currentness_unproven");
            if (!MatchesSnapshot(member, observation.Snapshot))
                return Hold("progress_snapshot_pin_mismatch");

            var rows = observation.MatchingRows;
            if (rows.Count > observation.Snapshot.AcceptedRows)
                return Hold("progress_read_accounting_invalid");
            if (rows.Count > 1)
                return Hold("progress_evidence_duplicate");
            foreach (var row in rows)
            {
                if (!ValidRow(row, "LegacyLms") || row.NaturalIdentity != query.NaturalIdentity ||
                    !row.Fields.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(observation.Snapshot.Fields.Select(f => f.Name)) ||
                    !ExactParents(row, "LegacyLms", request.LearnerIdentity, request.CourseIdentity) ||
                    Cell(row, "session_start_date") != Cell(enrollment, "session_start_date"))
                    return Hold("progress_evidence_row_or_identity_invalid");
                matches.Add((member,row));
            }
        }

        if (matches.Count != 1)
            return Hold(matches.Count == 0 ? "progress_evidence_missing" : "progress_evidence_duplicate");
        var (chosen, evidenceRow) = matches[0];
        if (!KnownCurriculum(evidenceRow) || Cell(evidenceRow, "progress_contract") != Contract)
            return Hold("progress_curriculum_or_contract_unknown");
        if (Cell(evidenceRow, "enrollment_status") != "Completed")
            return Hold("progress_status_disagrees");

        var modules = new List<SyntheticModuleEvidence>(Required.Length);
        foreach (var required in Required)
        {
            var state = Cell(evidenceRow, required.StateColumn);
            if (state != "Completed" || !Positive(Cell(evidenceRow,required.VersionColumn),out var version))
                return Hold("mandatory_module_incomplete_or_version_unproven");
            // Module versions are independent positive observed revisions; never compare them to source or target CAS.
            modules.Add(new(required.Module,state,version));
        }

        var checkedMembers = Array.AsReadOnly(members.OrderBy(m => m.MemberId).ToArray());
        var proof = new SyntheticProgressProof(query,request.Policy,Contract,request.LearnerIdentity,request.CourseIdentity,
            CourseCode,CourseRevision,Cell(enrollment,"session_start_date")!,source.SourceConnectionId,enrollment.ExternalId!,
            enrollment.RowNumber,enrollment.Hash,enrollment.SourceVersion!.Value,chosen,evidenceRow.ExternalId!,evidenceRow.RowNumber,
            evidenceRow.Hash,evidenceRow.SourceVersion!.Value,modules.AsReadOnly(),checkedMembers,"");
        proof = proof with { Digest = Digest(proof) };
        return new("mandatory_progress_complete",new(query,chosen.SourceConnectionId,"LegacyLms",EnrollmentProgressState.MandatoryCompleted,
            true,proof.Digest),proof);
    }

    private static bool MatchesSnapshot(LmsEvidenceMemberPin member, SealedSnapshot snapshot)
    {
        if (snapshot.Id != member.SnapshotId || snapshot.DatasetId != member.DatasetId ||
            snapshot.Sha256 != member.ContentHash || snapshot.SchemaVersion != member.SchemaVersion ||
            snapshot.Version != member.SnapshotVersion || snapshot.SchemaDigest != member.SchemaDigest ||
            snapshot.ParserVersion != member.ParserVersion || snapshot.ProjectionRevision != member.ProjectionRevision ||
            snapshot.SourceConnectionId != member.SourceConnectionId || snapshot.SourceSystem != "LegacyLms" ||
            snapshot.EntityKind != "enrollment" || snapshot.AcceptedRows < 0 || snapshot.RejectedRows != 0)
            return false;

        var schema = snapshot.Fields.OrderBy(f => f.Ordinal).ToArray();
        if (!schema.Select(f => f.Ordinal).SequenceEqual(Enumerable.Range(0,schema.Length)))
            return false;
        var names = schema.Select(f => f.Name).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            MandatoryColumns.Any(required => !names.Contains(required,StringComparer.Ordinal)))
            return false;
        // Intake's header digest hashes the exact ordered header name array with the import JSON options.
        return member.SchemaDigest == Sha256(JsonSerializer.SerializeToUtf8Bytes(names,ImportJobHandler.Json));
    }

    private static bool ValidRow(SourceRecordRef row,string system)
    {
        if (row.RowNumber < 2 || row.IdentityProblem is not null ||
            row.Fields is null || row.Fields.Values.Any(v => v is null || !Enum.IsDefined(v.Kind)) ||
            !Positive(Cell(row,"source_version"),out var version) || row.SourceVersion != version)
            return false;
        var projection = EntityIdentityProjector.Project(new(system,EntityKind.Enrollment),row.Fields);
        if (projection.IdentityProblem is not null || projection.ExternalId is null || projection.NaturalIdentity is null ||
            row.ExternalId != projection.ExternalId || row.NaturalIdentity != projection.NaturalIdentity)
            return false;
        // ImportJobHandler orders names using StringComparer.Ordinal and serializes Dictionary<string,SourceValue>
        // with these same options. JSONB may reorder keys on read; restore the intake canonical order.
        var canonical = row.Fields.OrderBy(cell => cell.Key,StringComparer.Ordinal)
            .ToDictionary(cell => cell.Key,cell => cell.Value,StringComparer.Ordinal);
        return row.Hash == Sha256(JsonSerializer.SerializeToUtf8Bytes(canonical,ImportJobHandler.Json));
    }

    private static bool ExactParents(SourceRecordRef row,string system,string learner,string course) =>
        EntityIdentityProjector.Project(new(system,EntityKind.Learner),row.Fields).NaturalIdentity is { } projectedLearner &&
        projectedLearner == learner &&
        EntityIdentityProjector.Project(new(system,EntityKind.Course),row.Fields).NaturalIdentity is { } projectedCourse &&
        projectedCourse == course;

    private static bool KnownCurriculum(SourceRecordRef row) =>
        IdentityOwnershipSafety.NormalizeToken(Cell(row,"course_code")) == CourseCode &&
        IdentityOwnershipSafety.NormalizeToken(Cell(row,"course_revision")) == CourseRevision;

    private static string? Cell(SourceRecordRef row,string field) =>
        row.Field(field) is { Kind:SourceValueKind.Value } value ? value.Text : null;

    private static bool Positive(string? text,out long version) =>
        long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out version) && version > 0;

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Digest(SyntheticProgressProof proof)
    {
        // Explicit length-prefixed domain and ordered fields. No raw client digest or target concurrency version.
        var canonical = new StringBuilder("coaequo-synthetic-progress-proof-v1\n");
        void Add(string text) => canonical.Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
        void Id(Guid value) => Add(value.ToString("D"));
        void Number(long value) => Add(value.ToString(CultureInfo.InvariantCulture));
        void Member(LmsEvidenceMemberPin pin)
        {
            Id(pin.TenantId); Id(pin.NamespaceId); Id(pin.MemberId); Id(pin.SourceConnectionId);
            Id(pin.DatasetId); Id(pin.SnapshotId); Add(pin.ContentHash); Number(pin.SchemaVersion);
            Number(pin.SnapshotVersion); Add(pin.SchemaDigest); Number(pin.ParserVersion); Add(pin.ProjectionRevision);
        }

        Id(proof.Scope.TenantId); Id(proof.Scope.NamespaceId); Add("enrollment"); Add(proof.Scope.NaturalIdentity);
        Id(proof.Policy.RevisionId); Number(proof.Policy.Revision); Add(proof.Policy.Digest);
        Add(proof.Contract); Add("LegacyTms"); Add("LegacyLms"); Add("source_evidence");
        Add(proof.LearnerIdentity); Add(proof.CourseIdentity); Add(proof.CourseCode); Add(proof.CourseRevision); Add(proof.SessionStartDate);
        Id(proof.EnrollmentSourceConnectionId); Add(proof.EnrollmentSourceExternalId); Number(proof.EnrollmentSourceRowNumber);
        Add(proof.EnrollmentSourceRowHash); Number(proof.EnrollmentSourceVersion);
        Member(proof.EvidenceMember); Add(proof.EvidenceExternalId); Number(proof.EvidenceRowNumber);
        Add(proof.EvidenceRowHash); Number(proof.EvidenceSourceVersion);
        Number(proof.RequiredModules.Count);
        foreach (var module in proof.RequiredModules)
        {
            Add(module.ModuleCode); Add(module.State); Number(module.Version);
        }
        Number(proof.QueriedMembers.Count);
        foreach (var member in proof.QueriedMembers)
            Member(member);
        return Sha256(Encoding.UTF8.GetBytes(canonical.ToString()));
    }
}
