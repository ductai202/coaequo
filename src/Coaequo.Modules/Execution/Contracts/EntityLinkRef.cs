using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Contracts;

/// <summary>A stored, scoped link record. Does not assert its target version is still current.</summary>
public sealed record EntityLinkRef(Guid TenantId,Guid NamespaceId,EntityKind EntityKind,Guid SourceConnectionId,
    string SourceExternalId,string Identity,string TargetId,long TargetVersion,Guid ItemId);
