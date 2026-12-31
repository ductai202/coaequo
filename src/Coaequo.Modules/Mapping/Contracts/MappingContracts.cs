
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Contracts;

public sealed record PipelineStep(string Op, string? Source = null, IReadOnlyList<string>? Sources = null,
    string? Value = null, string? Format = null, string? Culture = null, IReadOnlyDictionary<string, string>? Table = null,
    string? Separator = null, int? Index = null, string? Entity = null, string? Mode = null);
public sealed record FieldMapping(string TargetField, string DataType, bool Required, IReadOnlyList<PipelineStep> Pipeline);
public sealed record MappingVersion(Guid Id, long Version, Guid SnapshotId, string SnapshotHash,
    int SchemaVersion, int PolicyVersion, string Hash, IReadOnlyList<FieldMapping> Fields);
public sealed record MappingCandidate(string? SourceField, string Kind, string Evidence, IReadOnlyList<PipelineStep> Pipeline);
public sealed record MappingDecision(string TargetField, string Decision, long ExpectedVersion, string Reason,
    IReadOnlyList<PipelineStep>? Pipeline = null);

public sealed record TransformOutcome(string TargetField, SourceValueKind Presence, object? Value, string? Problem)
{
    public bool Succeeded => Problem is null;
}

public interface IPublishedMappingReader
{
    Task<bool> IsCurrentPublishedAsync(Guid tenantId, Guid mappingId, long version, string hash, CancellationToken ct) => Task.FromResult(false);
    Task<MappingVersion?> FindPublishedAsync(Guid tenantId, Guid mappingId, long version, CancellationToken ct);
}

public interface IMappingSuggestionService
{
    MappingCandidate Suggest(IReadOnlyList<SourceField> schema, string targetField);
}
