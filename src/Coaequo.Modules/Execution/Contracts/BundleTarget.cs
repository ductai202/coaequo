namespace Coaequo.Modules.Execution.Contracts;

public sealed record TypedTargetCapability(Guid CanonicalNamespaceId,string IdentityContractRevision,bool SupportsIdempotency,
 int IdempotencyRetentionSeconds,bool AtomicPreconditions,bool AtomicParentPreconditions,bool AbsenceProvesNoInFlight,string[] WritableEntityKinds);
public sealed record BundleTargetCapability(TargetCapability Learner,TypedTargetCapability Typed)
{
    public Guid NamespaceId=>Learner.CanonicalNamespaceId;
}
public sealed record BundleTargetLookup(Guid CanonicalNamespaceId,string EntityKind,string Identity,string Proof,
 bool ProvesNoPendingCommit,bool FencesOldDispatchers,IReadOnlyList<TargetRecord> Records);

/// <summary>Validation-only, read-only typed target boundary. Not authority to send or settle an effect.</summary>
public interface IBundleTargetReader
{
    Task<BundleTargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct);
    Task<BundleTargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string kind,string identity,CancellationToken ct);
}
