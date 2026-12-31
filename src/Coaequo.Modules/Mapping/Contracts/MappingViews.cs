
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Contracts;

public sealed record CreateMapping(Guid SnapshotId, string Name);
public sealed record PublishMapping(long ExpectedVersion, string Reason);
public sealed record MappingListItem(Guid Id, string Name, Guid SnapshotId, long Revision,
    long? PublishedVersion, string Status);
public sealed record FieldMappingView(string TargetField, string DataType, bool Required, MappingCandidate Suggestion,
    string? Decision, IReadOnlyList<PipelineStep>? Pipeline, string? Reason, string Status);
public sealed record MappingView(Guid Id, string Name, Guid SnapshotId, string SnapshotHash,
    long Revision, long? PublishedVersion, string Status, string? Hash, int PolicyVersion,
    IReadOnlyList<SourceField> SourceFields, IReadOnlyList<FieldMappingView> Fields, IReadOnlyList<string> AllowedActions);
public sealed record MappingFieldPreview(string TargetField, int SampleCount, int Ready, int Held,
    IReadOnlyList<RejectionCount> ProblemCounts, string Coverage = "BoundedSample");
