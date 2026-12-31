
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
        long AcceptedRows, long RejectedRows, Guid SourceConnectionId, string? SourceSystem, string? EntityKind,
        string? SchemaDigest,int ParserVersion);
    private sealed record Payload(long RowNumber, string Hash, string Json, string? ExternalId, long? SourceVersion,
        string? NaturalIdentity, string? IdentityProblem,bool Typed);

    public async Task<SealedSnapshot?> FindSealedAsync(Guid tenantId, Guid snapshotId, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return await FindSealedAsync(tx,snapshotId,ct);
    }

    public static async Task<SealedSnapshot?> FindSealedAsync(ScopedTransaction tx,Guid snapshotId,CancellationToken ct)
    {
        var tenantId=tx.TenantId;
        var h = await tx.Connection.QuerySingleOrDefaultAsync<Header>(Cmd(tx, """
            SELECT s.id,s.dataset_id AS DatasetId,s.content_hash AS Sha256,s.snapshot_version AS SchemaVersion,
                s.revision AS Version,s.accepted_count AS AcceptedRows,s.rejected_count AS RejectedRows,
                coalesce(s.source_connection_id,d.connection_id) AS SourceConnectionId,
                s.source_system AS SourceSystem,s.entity_kind AS EntityKind,s.schema_digest AS SchemaDigest,s.parser_version AS ParserVersion
            FROM sources.snapshot s JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
            WHERE s.tenant_id=@tenantId AND s.id=@snapshotId AND s.state='Sealed'
            """, new { tenantId, snapshotId }, ct));
        if (h is null)
            return null;
        var fields = (await tx.Connection.QueryAsync<SourceField>(Cmd(tx, """
            SELECT f.name,p.data_type AS Kind,f.ordinal FROM sources.schema_field f
            JOIN sources.field_profile p USING(tenant_id,snapshot_id,ordinal)
            WHERE f.tenant_id=@tenantId AND f.snapshot_id=@snapshotId ORDER BY f.ordinal
            """, new { tenantId, snapshotId }, ct))).AsList();
        return new(h.Id, h.DatasetId, h.Sha256, h.SchemaVersion, h.Version, fields, h.AcceptedRows, h.RejectedRows)
        {
            SourceConnectionId = h.SourceConnectionId, SourceSystem = h.SourceSystem, EntityKind = h.EntityKind,
            SchemaDigest=h.SchemaDigest,ParserVersion=h.ParserVersion,ProjectionRevision=h.SourceSystem is null ? null : "typed-csv-v1"
        };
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
                r.external_id AS ExternalId,r.source_version AS SourceVersion,
                r.natural_identity AS NaturalIdentity,r.identity_problem AS IdentityProblem,(s.source_system IS NOT NULL) AS Typed
            FROM sources.source_record r JOIN sources.snapshot s ON s.tenant_id=r.tenant_id AND s.id=r.snapshot_id
            WHERE r.tenant_id=@TenantId AND r.snapshot_id=@SnapshotId AND r.row_number>@AfterRow AND s.state='Sealed'
            ORDER BY r.row_number LIMIT @limit
            """, new { cursor.TenantId, cursor.SnapshotId, cursor.AfterRow, limit }, ct));
        return rows.Select(r => new SourceRecordRef(r.RowNumber, r.Hash,
            (r.Typed?TypedSourceRowIntegrity.ParseStoredPayload(r.Json):
                JsonSerializer.Deserialize<Dictionary<string, SourceValue>>(r.Json, ImportJobHandler.Json))
            ?? throw new InvalidDataException("Stored source record representation invalid."))
        {
            ExternalId = r.ExternalId, SourceVersion = r.SourceVersion,
            NaturalIdentity = r.NaturalIdentity, IdentityProblem = r.IdentityProblem
        }).ToArray();
    }
}
