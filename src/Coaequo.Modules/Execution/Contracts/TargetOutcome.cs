using System.Text.Json;

namespace Coaequo.Modules.Execution.Contracts;

public interface ITargetOutcomeReader
{
    Task<TargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct);
    Task<TargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string identity,CancellationToken ct);
}

public sealed record TargetCapability(Guid CanonicalNamespaceId,string IdentityContractRevision,
    bool SupportsIdempotency,int IdempotencyRetentionSeconds,bool AtomicPreconditions,bool AbsenceProvesNoInFlight);

public sealed record TargetLookup(Guid CanonicalNamespaceId,string Identity,string Proof,
    bool ProvesNoPendingCommit,bool FencesOldDispatchers,IReadOnlyList<TargetRecord> Records);

public sealed record TargetRecord(string TargetId,long TargetVersion,string PayloadDigest,JsonElement Fields,
    string Operation,long? ExpectedVersion,string? EffectKey);

public sealed class TargetUnavailableException(string code) : Exception(code)
{
    public string Code => Message;
}
