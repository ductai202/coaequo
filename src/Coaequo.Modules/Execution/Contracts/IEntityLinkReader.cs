using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Contracts;

public sealed record EntityLinkQuery(Guid NamespaceId,EntityKind EntityKind,Guid SourceConnectionId,
    string SourceExternalId,string Identity);

/// <summary>No link plus a hold reason is unavailable evidence, never permission to fall back to matching.
/// A returned stored link still requires authoritative current target readback and plan/owner revalidation.</summary>
public sealed record EntityLinkLookup(EntityLinkRef? Link,string? HoldReason);

public interface IEntityLinkReader
{
    Task<EntityLinkLookup> FindAsync(CurrentScope scope,EntityLinkQuery query,CancellationToken ct);
}
