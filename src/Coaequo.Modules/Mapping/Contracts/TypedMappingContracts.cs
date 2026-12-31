using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Contracts;

public sealed record CreateTypedMapping(Guid SnapshotId,string Name,PolicyRevisionRef ExpectedPolicy);
public sealed record PublishTypedMapping(long ExpectedVersion,PolicyRevisionRef ExpectedPolicy,string Reason);
public sealed record TypedMappingListItem(Guid Id,string Name,Guid SnapshotId,string EntityKind,long Revision,
    long? PublishedVersion,string Status,PolicyRevisionRef Policy);
public sealed record TypedMappingView(Guid Id,string Name,Guid SnapshotId,string SnapshotHash,long SnapshotRevision,
    int SchemaVersion,string SchemaDigest,int ParserVersion,Guid SourceConnectionId,string SourceSystem,string EntityKind,
    string ProjectionRevision,PolicyRevisionRef Policy,long Revision,long? PublishedVersion,string Status,string? Hash,
    IReadOnlyList<SourceField> SourceFields,IReadOnlyList<FieldMappingView> Fields,string[] AllowedActions);

public sealed record TypedMappingVersion(Guid Id,long Version,Guid SnapshotId,string SnapshotHash,long SnapshotRevision,
    int SchemaVersion,string SchemaDigest,int ParserVersion,string ProjectionRevision,Guid SourceConnectionId,string SourceSystem,
    string EntityKind,PolicyRevisionRef Policy,string Hash,IReadOnlyList<FieldMapping> Fields);

/// <summary>Read current verified typed publication; separate from the V1 learner reader.</summary>
public interface ITypedPublishedMappingReader
{
    Task<TypedMappingVersion?> FindPublishedAsync(Guid tenantId,Guid mappingId,long version,CancellationToken ct);
}
