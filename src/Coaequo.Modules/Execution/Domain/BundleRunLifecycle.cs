namespace Coaequo.Modules.Execution.Domain;

// Pure planning input only. No storage, dispatch, mutation, or authorization. All facts must later
// originate from locked/current evidence; default unknown is conservative.
internal enum BundleApprovalDisposition { Unknown, Pending, Approved, Rejected }
internal enum BundleRunPhase { Unknown, NotStarted, Started, Terminal }
internal enum BundlePolicyRelation { Unverified, Current, Changed }
internal enum BundleExpiryPath
{
    HoldForVerification, NoExpiryAction, PreDispatchRenewalCandidate,
    ParkForFreshSuccessor, PolicyChangeRequired, RejectedVeto, TerminalNoResume
}
internal sealed record BundleExpiryFacts(BundleApprovalDisposition Approval,BundleRunPhase RunPhase,BundlePolicyRelation Policy,
    DateTimeOffset ExpiresAt,DateTimeOffset Now,bool EvidenceComplete,bool HasPriorExecution,bool HasPriorTransfer);
internal sealed record BundleRemainingItemFacts(string State,string Operation,bool EvidenceComplete,bool ExplicitlySelected,bool PreviouslySelected,
    long Sequence,long LeaseEpoch,DateTimeOffset? LeaseUntil,Guid? EffectId,bool HasTargetEffect,bool HasWriteAttempt,bool HasUnresolvedOwner,bool HasPriorTransfer);

internal static class BundleRunLifecycle
{
    // Returns a planning/review hint, never admission permission. Unknown facts fail closed.
    internal static BundleExpiryPath ClassifyExpiry(BundleExpiryFacts facts)
    {
        if(!facts.EvidenceComplete || facts.ExpiresAt==default || facts.Now==default ||
           facts.Approval is not (BundleApprovalDisposition.Pending or BundleApprovalDisposition.Approved or BundleApprovalDisposition.Rejected) ||
           facts.RunPhase is not (BundleRunPhase.NotStarted or BundleRunPhase.Started or BundleRunPhase.Terminal) ||
           facts.Policy is not (BundlePolicyRelation.Current or BundlePolicyRelation.Changed))
            return BundleExpiryPath.HoldForVerification;
        if(facts.Approval==BundleApprovalDisposition.Rejected)
            return BundleExpiryPath.RejectedVeto;
        if(facts.RunPhase==BundleRunPhase.Terminal)
            return BundleExpiryPath.TerminalNoResume;
        if((facts.RunPhase==BundleRunPhase.Started && facts.Approval!=BundleApprovalDisposition.Approved) ||
           (facts.RunPhase==BundleRunPhase.NotStarted && facts.HasPriorExecution))
            return BundleExpiryPath.HoldForVerification;
        if(facts.Policy==BundlePolicyRelation.Changed)
            return BundleExpiryPath.PolicyChangeRequired;
        // A prior transfer excludes unchanged pre-dispatch renewal; a verified policy change
        // still follows its separate existing review workflow, never replaying transferred items.
        if(facts.RunPhase==BundleRunPhase.NotStarted && facts.HasPriorTransfer)
            return BundleExpiryPath.HoldForVerification;
        if(facts.ExpiresAt>facts.Now)
            return BundleExpiryPath.NoExpiryAction;
        return facts.RunPhase==BundleRunPhase.NotStarted
            ? BundleExpiryPath.PreDispatchRenewalCandidate
            : BundleExpiryPath.ParkForFreshSuccessor;
    }

    // Only a potential selection: a later current-scope transaction must prove every fact and all
    // predecessor, target, dependency, role and approval pins. This never starts/resumes a run.
    internal static bool IsPotentialSuccessorItem(BundleRemainingItemFacts facts)=>
        facts.EvidenceComplete && facts.ExplicitlySelected && facts.PreviouslySelected &&
        facts.State=="Pending" && facts.Operation is ("create" or "update") &&
        facts.Sequence==0 && facts.LeaseEpoch==0 && facts.LeaseUntil is null && facts.EffectId is null &&
        !facts.HasTargetEffect && !facts.HasWriteAttempt && !facts.HasUnresolvedOwner && !facts.HasPriorTransfer;
}
