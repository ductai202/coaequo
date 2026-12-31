using System.Text.Json.Serialization;

namespace Coaequo.Modules.Sources.Contracts;

public sealed record ConnectionView(Guid Id, string Name, string Kind, string? TargetNamespace, string Status, long Version)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceSystem { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EntityKind { get; init; }
}
public sealed record CreateConnection(string Name, string Kind, string? TargetNamespace = null,
    string? SourceSystem = null, string? EntityKind = null);
public sealed record SnapshotView(Guid Id, Guid DatasetId, string Status, long Revision, string Sha256,
    long Read, long Accepted, long Rejected, string? ProblemCode, IReadOnlyList<string> AllowedActions, DateTime CreatedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SourceConnectionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceSystem { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EntityKind { get; init; }
}
public sealed record DatasetView(Guid Id, string Name, Guid SourceConnectionId, SnapshotView? LatestSnapshot);
public sealed record SourcePresence(long Missing, long Null, long Empty, long Placeholder, long Value);
public sealed record FieldProfileView(string Name, int Ordinal, string DataType, SourcePresence Presence,
    long DistinctCount, bool CandidateKey, bool ClassifiedPersonal);
public sealed record RejectionCount(string Code, long Count);
public sealed record ProfileView(SnapshotView Snapshot, IReadOnlyList<FieldProfileView> Fields,
    IReadOnlyList<RejectionCount> Rejections, bool Complete);
public sealed record ResumeImport(long ExpectedVersion, string Reason);
