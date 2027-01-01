using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Domain;

// Pure proof comparison over a future 016 caller's independently verified, current inputs.
// Planned and separately approved existing-link references are mutually exclusive.
internal sealed record BundleParentPin(Guid TenantId,Guid NamespaceId,Guid ChildPlanId,Guid ChildItemId,
    EntityKind ChildKind,EntityKind ParentKind,string ParentIdentity,Guid SourceConnectionId,string SourceExternalId,
    Guid? PlannedParentItemId,Guid? ApprovedLinkItemId,string? ApprovedTargetId,long? ApprovedTargetVersion);
internal sealed record BundleParentFacts(Guid TenantId,Guid? ParentPlanId,Guid ParentItemId,string ParentState,
    bool CurrentEvidenceVerified,bool ParentPossiblyUnsettled,bool AtomicParentPreconditions,EntityLinkRef? Link,BundleTargetLookup? Lookup);
internal enum BundleParentEligibility
{
    Unverified, UnsupportedCapability, WaitingForParent, ParentUncertain, ParentBlocked,
    MissingReference, ScopeMismatch, ReferenceChanged, VerifiedReference
}
internal static class BundleDependencyEligibility
{
    // Never a dispatch grant: VerifiedReference means the compared proof agrees at read time.
    internal static BundleParentEligibility Evaluate(BundleParentPin pin,BundleParentFacts facts)
    {
        if(pin.TenantId==Guid.Empty || pin.NamespaceId==Guid.Empty || pin.ChildPlanId==Guid.Empty ||
           pin.ChildItemId==Guid.Empty || pin.SourceConnectionId==Guid.Empty || !ValidTypedToken(pin.SourceExternalId) ||
           pin.ChildKind!=EntityKind.Enrollment || pin.ParentKind is not (EntityKind.Learner or EntityKind.Course) ||
           !ValidIdentity(pin.ParentKind,pin.ParentIdentity) ||
           pin.PlannedParentItemId.HasValue==pin.ApprovedLinkItemId.HasValue)
            return BundleParentEligibility.MissingReference;

        var planned=pin.PlannedParentItemId.HasValue;
        var expectedItem=pin.PlannedParentItemId??pin.ApprovedLinkItemId!.Value;
        if(expectedItem==Guid.Empty || expectedItem==pin.ChildItemId ||
           planned && (pin.ApprovedTargetId is not null || pin.ApprovedTargetVersion.HasValue) ||
           !planned && (!ValidTargetId(pin.ApprovedTargetId) || pin.ApprovedTargetVersion is null or <=0))
            return BundleParentEligibility.MissingReference;

        if(facts.TenantId!=pin.TenantId || facts.ParentItemId!=expectedItem ||
           planned && facts.ParentPlanId!=pin.ChildPlanId)
            return BundleParentEligibility.ScopeMismatch;
        if(!facts.CurrentEvidenceVerified || facts.ParentPlanId is null || facts.ParentPlanId==Guid.Empty)
            return BundleParentEligibility.Unverified;
        if(!facts.AtomicParentPreconditions)
            return BundleParentEligibility.UnsupportedCapability;
        if(facts.ParentPossiblyUnsettled || facts.ParentState=="Unknown")
            return BundleParentEligibility.ParentUncertain;
        if(facts.ParentState is "Pending" or "Sending")
            return planned?BundleParentEligibility.WaitingForParent:BundleParentEligibility.ParentBlocked;
        if(facts.ParentState=="Unchanged" && planned)
            return BundleParentEligibility.MissingReference; // must pin a separately approved existing link instead
        if(facts.ParentState is not ("Applied" or "Unchanged"))
            return BundleParentEligibility.ParentBlocked;

        if(facts.Link is not { } link)
            return BundleParentEligibility.MissingReference;
        if(link.TenantId!=pin.TenantId || link.NamespaceId!=pin.NamespaceId ||
           link.EntityKind!=pin.ParentKind || link.Identity!=pin.ParentIdentity || link.ItemId!=expectedItem ||
           link.SourceConnectionId!=pin.SourceConnectionId || link.SourceExternalId!=pin.SourceExternalId)
            return BundleParentEligibility.ScopeMismatch;
        if(!ValidTargetId(link.TargetId) || link.TargetVersion<=0)
            return BundleParentEligibility.Unverified;
        if(!planned && (link.TargetId!=pin.ApprovedTargetId || link.TargetVersion!=pin.ApprovedTargetVersion))
            return BundleParentEligibility.ReferenceChanged;

        if(facts.Lookup is not { } lookup)
            return BundleParentEligibility.Unverified;
        var kind=pin.ParentKind==EntityKind.Learner?"learner":"course";
        if(lookup.CanonicalNamespaceId!=pin.NamespaceId || lookup.EntityKind!=kind || lookup.Identity!=pin.ParentIdentity)
            return BundleParentEligibility.ScopeMismatch;
        if(lookup.Proof=="absentAtRead" && lookup.Records is {Count:0})
            return BundleParentEligibility.ReferenceChanged;
        if(lookup.Proof!="found" || lookup.Records is not {Count:1} || lookup.Records[0] is not { } record ||
           !ValidTargetId(record.TargetId) || record.TargetVersion<=0 ||
           record.Fields.ValueKind!=System.Text.Json.JsonValueKind.Object ||
           record.PayloadDigest is not {Length:64} || record.PayloadDigest.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return BundleParentEligibility.Unverified;
        return record.TargetId==link.TargetId && record.TargetVersion==link.TargetVersion
            ? BundleParentEligibility.VerifiedReference : BundleParentEligibility.ReferenceChanged;
    }

    private static bool ValidIdentity(EntityKind kind,string? identity)=>
        kind==EntityKind.Learner?ValidTypedToken(identity) && identity==identity!.ToUpperInvariant():
        identity is {Length:64} && identity.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    // Match the V2 source projector's token contract; the V1 learner validator stays unchanged.
    private static bool ValidTypedToken(string? value)=>value is {Length:>=1 and <=128} &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static bool ValidTargetId(string? id)=>
        long.TryParse(id,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var value) &&
        value>0 && value.ToString(System.Globalization.CultureInfo.InvariantCulture)==id;
}
