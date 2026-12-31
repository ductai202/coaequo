
namespace Coaequo.Modules.Sources.Contracts;

public enum SourceValueKind { Missing, Null, Empty, Placeholder, Value }
public sealed record SourceValue(SourceValueKind Kind, string? Text = null)
{
    public static readonly SourceValue Missing = new(SourceValueKind.Missing);
    public static SourceValue FromCell(string text) => text switch
    {
        "" => new(SourceValueKind.Empty, ""),
        @"\N" => new(SourceValueKind.Null),
        _ when text.Trim().Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
               text.Trim().Equals("Unknown", StringComparison.OrdinalIgnoreCase) => new(SourceValueKind.Placeholder, text),
        _ => new(SourceValueKind.Value, text)
    };
}

public sealed record SourceField(string Name, string Kind, int Ordinal);
public sealed record SealedSnapshot(Guid Id, Guid DatasetId, string Sha256, int SchemaVersion,
    long Version, IReadOnlyList<SourceField> Fields, long AcceptedRows, long RejectedRows)
{
    public Guid? SourceConnectionId { get; init; }
    public string? SourceSystem { get; init; }
    public string? EntityKind { get; init; }
    public string? SchemaDigest { get; init; }
    public int ParserVersion { get; init; }
    public string? ProjectionRevision { get; init; }
    public bool IsTyped => SourceSystem is not null;
}
public sealed record SourceReadCursor(Guid TenantId, Guid SnapshotId, long AfterRow = 0);
public sealed record SourceRecordRef(long RowNumber, string Hash, IReadOnlyDictionary<string, SourceValue> Fields)
{
    public string? ExternalId { get; init; }
    public long? SourceVersion { get; init; }
    public string? NaturalIdentity { get; init; }
    public string? IdentityProblem { get; init; }
    public SourceValue Field(string name) => Fields.TryGetValue(name, out var value) ? value : SourceValue.Missing;
}

public interface ISnapshotReader
{
    Task<SealedSnapshot?> FindSealedAsync(Guid tenantId, Guid snapshotId, CancellationToken ct);
    Task<bool> IsCurrentSealedAsync(Guid tenantId, Guid snapshotId, string hash, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<SourceRecordRef>> ReadPageAsync(SourceReadCursor cursor, int limit, CancellationToken ct);
}
