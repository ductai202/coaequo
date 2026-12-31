
using System.Text.Json;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Dapper;
using static Coaequo.Modules.Sources.Application.SourcesService;

namespace Coaequo.Modules.Sources.Infrastructure;

public sealed class SnapshotReader(Store store) : ISnapshotReader
{
    private sealed record Header(Guid Id, Guid DatasetId, string Sha256, int SchemaVersion, long Version,
        long AcceptedRows, long RejectedRows);
    private sealed record Payload(long RowNumber, string Hash, string Json, string? ExternalId, long? SourceVersion);

    public async Task<SealedSnapshot?> FindSealedAsync(Guid tenantId, Guid snapshotId, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        var h = await tx.Connection.QuerySingleOrDefaultAsync<Header>(Cmd(tx, """
            SELECT id,dataset_id AS DatasetId,content_hash AS Sha256,snapshot_version AS SchemaVersion,
                revision AS Version,accepted_count AS AcceptedRows,rejected_count AS RejectedRows
            FROM sources.snapshot WHERE tenant_id=@tenantId AND id=@snapshotId AND state='Sealed'
            """, new { tenantId, snapshotId }, ct));
        if (h is null)
            return null;
        var fields = (await tx.Connection.QueryAsync<SourceField>(Cmd(tx, """
            SELECT f.name,p.data_type AS Kind,f.ordinal FROM sources.schema_field f
            JOIN sources.field_profile p USING(tenant_id,snapshot_id,ordinal)
            WHERE f.tenant_id=@tenantId AND f.snapshot_id=@snapshotId ORDER BY f.ordinal
            """, new { tenantId, snapshotId }, ct))).AsList();
        return new(h.Id, h.DatasetId, h.Sha256, h.SchemaVersion, h.Version, fields, h.AcceptedRows, h.RejectedRows);
    }

    public async Task<bool> IsCurrentSealedAsync(Guid tenantId, Guid snapshotId, string hash, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return await IsCurrentSealedAsync(tx, snapshotId, hash, ct);
    }

    // Calling within dispatch intent also serializes this check with sealing the next snapshot.
    public static async Task<bool> IsCurrentSealedAsync(ScopedTransaction tx, Guid snapshotId, string hash, CancellationToken ct)
    {
        await LockAdmissionAsync(tx, ct);
        return await tx.Connection.ExecuteScalarAsync<bool>(Cmd(tx, """
            SELECT EXISTS(
                SELECT 1 FROM sources.snapshot s
                WHERE s.tenant_id=@tenantId AND s.id=@snapshotId AND s.state='Sealed' AND s.content_hash=@hash
                AND NOT EXISTS(
                    SELECT 1 FROM sources.snapshot n WHERE n.tenant_id=s.tenant_id AND n.dataset_id=s.dataset_id
                    AND n.snapshot_version>s.snapshot_version AND n.state='Sealed'
                )
            )
            """, new { tenantId = tx.TenantId, snapshotId, hash }, ct));
    }

    public async Task<IReadOnlyList<SourceRecordRef>> ReadPageAsync(SourceReadCursor cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 500 || cursor.AfterRow < 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Source pages have bounded positive size and logical row cursors.");
        await using var tx = await store.OpenAsync(cursor.TenantId, ct);
        var rows = await tx.Connection.QueryAsync<Payload>(Cmd(tx, """
            SELECT r.row_number AS RowNumber,r.content_hash AS Hash,r.payload::text AS Json,
                r.external_id AS ExternalId,r.source_version AS SourceVersion
            FROM sources.source_record r JOIN sources.snapshot s ON s.tenant_id=r.tenant_id AND s.id=r.snapshot_id
            WHERE r.tenant_id=@TenantId AND r.snapshot_id=@SnapshotId AND r.row_number>@AfterRow AND s.state='Sealed'
            ORDER BY r.row_number LIMIT @limit
            """, new { cursor.TenantId, cursor.SnapshotId, cursor.AfterRow, limit }, ct));
        return rows.Select(r => new SourceRecordRef(r.RowNumber, r.Hash,
            JsonSerializer.Deserialize<Dictionary<string, SourceValue>>(r.Json, ImportJobHandler.Json)
            ?? throw new InvalidDataException("Source record object required."))
        { ExternalId = r.ExternalId, SourceVersion = r.SourceVersion }).ToArray();
    }
}
