
using Amazon.Runtime;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using Npgsql;

namespace Coaequo.Modules.Sources.Application;

public sealed class SourceProblemException(string code, int statusCode,
    Guid? existingDatasetId = null, Guid? existingSnapshotId = null) : Exception(code)
{
    public string Code => Message;
    public int StatusCode { get; } = statusCode;
    public Guid? ExistingDatasetId { get; } = existingDatasetId;
    public Guid? ExistingSnapshotId { get; } = existingSnapshotId;
}

public sealed class SourcesService(Store store, IRawObjectStore objects, ImportLimits limits, DurableWorkSignal? signals = null)
{
    private const string ConnectionColumns = """
        id,name,kind,target_namespace AS TargetNamespace,'Ready' AS Status,revision AS Version,
        source_system AS SourceSystem,entity_kind AS EntityKind
        """;
    private sealed record ConnectionRow(Guid Id, string Name, string Kind, string? TargetNamespace,
        string Status, long Version, string? SourceSystem, string? EntityKind)
    {
        public ConnectionView View() => new(Id, Name, Kind, TargetNamespace, Status, Version)
        {
            SourceSystem = SourceSystem, EntityKind = EntityKind
        };
    }
    private const string SnapshotColumns = """
        id,dataset_id AS DatasetId,state AS Status,revision,content_hash AS Sha256,read_count AS Read,
        accepted_count AS Accepted,rejected_count AS Rejected,problem_code AS ProblemCode,created_at AS CreatedAt,
        source_connection_id AS SourceConnectionId,source_system AS SourceSystem,entity_kind AS EntityKind
        """;
    private sealed record SnapshotRow(Guid Id, Guid DatasetId, string Status, long Revision, string Sha256,
        long Read, long Accepted, long Rejected, string? ProblemCode, DateTime CreatedAt,
        Guid? SourceConnectionId, string? SourceSystem, string? EntityKind)
    {
        public SnapshotView View(bool engineer)
        {
            bool canResume = engineer && Status == "Failed" && ProblemCode == "object_read_unavailable";
            return new(Id, DatasetId, Status, Revision, Sha256, Read, Accepted, Rejected, ProblemCode,
                canResume ? ["resume"] : [], CreatedAt)
            {
                SourceConnectionId = SourceSystem is null ? null : SourceConnectionId,
                SourceSystem = SourceSystem, EntityKind = EntityKind
            };
        }
    }

    private sealed record ProfileRow(string Name, int Ordinal, string DataType, long Missing, long Null,
        long Empty, long Placeholder, long Value, long DistinctCount, bool CandidateKey, bool ClassifiedPersonal);

    public async Task<IReadOnlyList<ConnectionView>> ListConnectionsAsync(Guid tenantId, Guid? after, int limit, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return (await tx.Connection.QueryAsync<ConnectionRow>(Cmd(tx, $"""
            SELECT {ConnectionColumns} FROM sources.system_connection
            WHERE tenant_id=@tenantId AND (CAST(@after AS uuid) IS NULL OR id > @after)
            ORDER BY id LIMIT @limit
            """, new { tenantId, after, limit = Math.Clamp(limit, 1, 100) }, ct))).Select(r => r.View()).ToArray();
    }

    public async Task<ConnectionView?> FindConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return await FindConnectionInScopeAsync(tx, connectionId, ct);
    }

    private static async Task<ConnectionView?> FindConnectionInScopeAsync(ScopedTransaction tx, Guid id, CancellationToken ct) =>
        (await tx.Connection.QuerySingleOrDefaultAsync<ConnectionRow>(Cmd(tx, $"""
            SELECT {ConnectionColumns} FROM sources.system_connection WHERE tenant_id=@tenantId AND id=@id
            """, new { tenantId = tx.TenantId, id }, ct)))?.View();

    public async Task<ConnectionView> CreateConnectionAsync(CurrentScope scope, CreateConnection input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer", "TenantAdmin");
        var tenantId = scope.TenantId!.Value;
        var name = CleanLabel(input.Name);
        var targetNamespace = input.Kind == "LearnerSimulator" ? input.TargetNamespace ?? "primary" : input.TargetNamespace;
        if (input.Kind is not ("CsvSource" or "LearnerSimulator") ||
            (input.Kind == "LearnerSimulator" && targetNamespace is not ("primary" or "secondary" or "nonidempotent")) ||
            (input.Kind == "CsvSource" && targetNamespace is not null))
            throw new SourceProblemException("connection_kind_not_supported", 400);
        if ((input.SourceSystem is not null || input.EntityKind is not null) &&
            (input.Kind != "CsvSource" || SourceDeclaration.Parse(input.SourceSystem, input.EntityKind) is null))
        {
            throw new SourceProblemException("source_declaration_invalid", 400);
        }

        var id = Guid.CreateVersion7();
        await using var tx = await store.OpenAsync(tenantId, ct);
        await RequireActiveAsync(tx, ct);
        var result = await tx.Connection.QuerySingleOrDefaultAsync<ConnectionRow>(Cmd(tx, $"""
            INSERT INTO sources.system_connection(tenant_id,id,name,kind,target_namespace,source_system,entity_kind)
            VALUES(@tenantId,@id,@name,@kind,@targetNamespace,@sourceSystem,@entityKind)
            ON CONFLICT DO NOTHING RETURNING {ConnectionColumns}
            """, new { tenantId, id, name, input.Kind, targetNamespace, input.SourceSystem, input.EntityKind }, ct));
        if (result is null)
            throw new SourceProblemException("connection_name_exists", 409);
        await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "source.connection.created", id, input.Kind, ct);
        await tx.CommitAsync(ct);
        return result.View();
    }

    public async Task<IReadOnlyList<DatasetView>> ListDatasetsAsync(Guid tenantId, Guid? after, int limit,
        bool engineer, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        using var results = await tx.Connection.QueryMultipleAsync(Cmd(tx, $"""
            WITH paged AS (
                SELECT id,name,connection_id FROM sources.dataset WHERE tenant_id=@tenantId
                    AND (CAST(@after AS uuid) IS NULL OR id > @after) ORDER BY id LIMIT @limit
            ) SELECT id,name,connection_id AS SourceConnectionId FROM paged ORDER BY id;
            SELECT {SnapshotColumns} FROM sources.snapshot WHERE tenant_id=@tenantId AND id IN (
                SELECT (
                    SELECT s.id FROM sources.snapshot s WHERE s.tenant_id=@tenantId AND s.dataset_id=d.id
                    ORDER BY s.snapshot_version DESC LIMIT 1
                ) FROM sources.dataset d WHERE d.tenant_id=@tenantId
                    AND (CAST(@after AS uuid) IS NULL OR d.id > @after) ORDER BY d.id LIMIT @limit
            );
            """, new { tenantId, after, limit = Math.Clamp(limit, 1, 100) }, ct));
        var datasets = (await results.ReadAsync<DatasetRow>()).AsList();
        var latest = (await results.ReadAsync<SnapshotRow>()).ToDictionary(x => x.DatasetId, x => x.View(engineer));
        return datasets.Select(d => new DatasetView(d.Id, d.Name, d.SourceConnectionId, latest.GetValueOrDefault(d.Id))).ToArray();
    }

    private sealed record DatasetRow(Guid Id, string Name, Guid SourceConnectionId);

    public async Task<IReadOnlyList<SnapshotView>> ListSnapshotsAsync(Guid tenantId, Guid datasetId, Guid? after,
        int limit, bool engineer, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        var exists = await tx.Connection.ExecuteScalarAsync<bool>(Cmd(tx,
            "SELECT EXISTS(SELECT 1 FROM sources.dataset WHERE tenant_id=@tenantId AND id=@datasetId)",
            new { tenantId, datasetId }, ct));
        if (!exists)
            throw new SourceProblemException("dataset_not_found", 404);
        var rows = await tx.Connection.QueryAsync<SnapshotRow>(Cmd(tx, $"""
            SELECT {SnapshotColumns} FROM sources.snapshot WHERE tenant_id=@tenantId AND dataset_id=@datasetId
                AND (CAST(@after AS uuid) IS NULL OR id < @after) ORDER BY id DESC LIMIT @limit
            """, new { tenantId, datasetId, after, limit = Math.Clamp(limit, 1, 100) }, ct));
        return rows.Select(r => r.View(engineer)).ToArray();
    }

    public async Task<ProfileView> GetProfileAsync(Guid tenantId, Guid snapshotId, bool engineer, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        var row = await FindSnapshotAsync(tx, snapshotId, ct)
            ?? throw new SourceProblemException("snapshot_not_found", 404);
        if (row.Status != "Sealed")
            return new(row.View(engineer), [], [], false);
        var fields = await tx.Connection.QueryAsync<ProfileRow>(Cmd(tx, """
            SELECT f.name,p.ordinal,p.data_type AS DataType,p.missing_count AS Missing,p.null_count AS Null,
                p.empty_count AS Empty,p.placeholder_count AS Placeholder,p.value_count AS Value,
                p.distinct_count AS DistinctCount,p.candidate_key AS CandidateKey,p.classified_personal AS ClassifiedPersonal
            FROM sources.field_profile p JOIN sources.schema_field f USING(tenant_id,snapshot_id,ordinal)
            WHERE p.tenant_id=@tenantId AND p.snapshot_id=@snapshotId ORDER BY p.ordinal
            """, new { tenantId, snapshotId }, ct));
        var rejections = await tx.Connection.QueryAsync<RejectionCount>(Cmd(tx, """
            SELECT problem_code AS Code,count(*) AS Count FROM sources.rejected_row
            WHERE tenant_id=@tenantId AND snapshot_id=@snapshotId GROUP BY problem_code ORDER BY problem_code
            """, new { tenantId, snapshotId }, ct));
        return new(row.View(engineer), fields.Select(f => new FieldProfileView(f.Name, f.Ordinal, f.DataType,
            new(f.Missing, f.Null, f.Empty, f.Placeholder, f.Value), f.DistinctCount, f.CandidateKey,
            f.ClassifiedPersonal)).ToArray(), rejections.AsList(), true);
    }

    public async Task<SnapshotView> UploadAsync(CurrentScope scope, string datasetName, Guid sourceConnectionId,
        CsvDialect dialect, RawFile raw, string? duplicatePolicy, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        var tenantId = scope.TenantId!.Value;
        var name = CleanLabel(datasetName);
        CsvStream.ValidateDialect(dialect);
        if (raw.Length > limits.MaxUploadBytes)
            throw new SourceProblemException("upload_too_large", 413);
        if (duplicatePolicy is not (null or "use-existing" or "new-snapshot"))
            throw new SourceProblemException("duplicate_policy_invalid", 400);
        Guid snapshotId = Guid.CreateVersion7();
        await using (var tx = await store.OpenAsync(tenantId, ct))
        {
            await LockAdmissionAsync(tx, ct);
            await RequireActiveAsync(tx, ct);
            var source = await FindConnectionInScopeAsync(tx, sourceConnectionId, ct);
            if (source?.Kind != "CsvSource")
                throw new SourceProblemException("source_connection_not_found", 404);
            await tx.Connection.ExecuteAsync(Cmd(tx, """
                UPDATE sources.snapshot SET state='Failed',problem_code='object_upload_interrupted',revision=revision+1
                WHERE tenant_id=@tenantId AND state='Receiving' AND created_at < clock_timestamp() - interval '5 minutes'
                """, new { tenantId }, ct));
            var duplicate = await tx.Connection.QueryFirstOrDefaultAsync<SnapshotRow>(Cmd(tx, $"""
                SELECT {SnapshotColumns} FROM sources.snapshot
                WHERE tenant_id=@tenantId AND content_hash=@sha AND state IN ('Receiving','Importing','Profiling','Sealed')
                    AND encoding=@encoding AND delimiter=@delimiter
                    AND ((@sourceSystem::text IS NULL AND source_system IS NULL)
                        OR (source_system=@sourceSystem AND source_connection_id=@sourceConnectionId))
                ORDER BY (state='Sealed') DESC,created_at DESC LIMIT 1
                """, new { tenantId, sourceConnectionId, source.SourceSystem, sha = raw.Sha256,
                    encoding = dialect.EncodingName, delimiter = dialect.Delimiter.ToString() }, ct));
            if (duplicate is not null && duplicatePolicy != "new-snapshot")
            {
                if (duplicate.Status == "Receiving")
                    throw new SourceProblemException("upload_in_progress", 409, duplicate.DatasetId, duplicate.Id);
                if (duplicatePolicy == "use-existing")
                    return duplicate.View(engineer: true);
                throw new SourceProblemException("duplicate_file", 409, duplicate.DatasetId, duplicate.Id);
            }
            var activeCount = await tx.Connection.ExecuteScalarAsync<long>(Cmd(tx, """
                SELECT count(*) FROM sources.snapshot WHERE tenant_id=@tenantId AND state IN ('Receiving','Importing','Profiling')
                """, new { tenantId }, ct));
            if (activeCount >= 4)
                throw new SourceProblemException("import_queue_full", 429);

            var proposedDatasetId = Guid.CreateVersion7();
            await tx.Connection.ExecuteAsync(Cmd(tx, """
                INSERT INTO sources.dataset(tenant_id,id,connection_id,name)
                VALUES(@tenantId,@proposedDatasetId,@sourceConnectionId,@name) ON CONFLICT DO NOTHING
                """, new { tenantId, proposedDatasetId, sourceConnectionId, name }, ct));
            var datasetId = await tx.Connection.QuerySingleAsync<Guid>(Cmd(tx, """
                SELECT id FROM sources.dataset WHERE tenant_id=@tenantId AND connection_id=@sourceConnectionId AND lower(name)=lower(@name)
                """, new { tenantId, sourceConnectionId, name }, ct));
            int next = await tx.Connection.QuerySingleAsync<int>(Cmd(tx, """
                SELECT coalesce(max(snapshot_version),0)+1 FROM sources.snapshot WHERE tenant_id=@tenantId AND dataset_id=@datasetId
                """, new { tenantId, datasetId }, ct));
            await tx.Connection.ExecuteAsync(Cmd(tx, """
                INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,
                    content_hash,content_length,encoding,delimiter,parser_version,requested_by)
                VALUES(@tenantId,@snapshotId,@datasetId,@next,'Receiving',@key,@sha,@size,@encoding,
                    @delimiter,@parser,@actor)
                """, new { tenantId, snapshotId, datasetId, next, key = S3ObjectStore.Key(tenantId, snapshotId),
                    sha = raw.Sha256, size = raw.Length, encoding = dialect.EncodingName,
                    delimiter = dialect.Delimiter.ToString(), parser = CsvStream.ParserVersion, actor = scope.ActorId }, ct));
            await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "source.upload.reserved", snapshotId, null, ct);
            await tx.CommitAsync(ct);
        }
        try
        {
            await objects.PutAsync(tenantId, snapshotId, raw, ct);
        }
        catch (Exception ex) when (ex is AmazonServiceException or HttpRequestException or IOException or CsvImportException or TimeoutException)
        {
            await SetUploadFailedAsync(tenantId, scope.ActorId, snapshotId, ct);
            throw new SourceProblemException("object_upload_unavailable", 503);
        }

        await using (var tx = await store.OpenAsync(tenantId, ct))
        {
            await LockAdmissionAsync(tx, ct);
            await RequireActiveAsync(tx, ct);
            var scheduled = await tx.Connection.QuerySingleOrDefaultAsync<SnapshotRow>(Cmd(tx, $"""
                UPDATE sources.snapshot SET state='Importing',revision=revision+1
                WHERE tenant_id=@tenantId AND id=@snapshotId AND state='Receiving' RETURNING {SnapshotColumns}
                """, new { tenantId, snapshotId }, ct)) ?? throw new SourceProblemException("upload_not_admitted", 409);
            await SetDiscoveryAsync(tx, ct);
            await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "source.import.queued", snapshotId, null, ct);
            await (signals ?? new DurableWorkSignal()).PublishAndCommitAsync(tx, "import", ct);
            return scheduled.View(engineer: true);
        }
    }

    public async Task<SnapshotView> ResumeAsync(CurrentScope scope, Guid snapshotId, ResumeImport input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        var tenantId = scope.TenantId!.Value;
        ValidateReason(input.Reason);
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        await RequireActiveAsync(tx, ct);
        var old = await FindSnapshotAsync(tx, snapshotId, ct) ?? throw new SourceProblemException("snapshot_not_found", 404);
        if (old.Revision != input.ExpectedVersion || old.ProblemCode != "object_read_unavailable" || old.Status != "Failed")
            throw new SourceProblemException("import_resume_conflict", 409);
        var activeCount = await tx.Connection.ExecuteScalarAsync<long>(Cmd(tx, """
            SELECT count(*) FROM sources.snapshot WHERE tenant_id=@tenantId AND state IN ('Receiving','Importing','Profiling')
            """, new { tenantId }, ct));
        if (activeCount >= 4)
            throw new SourceProblemException("import_queue_full", 429);
        var row = await tx.Connection.QuerySingleAsync<SnapshotRow>(Cmd(tx, $"""
            UPDATE sources.snapshot SET state='Importing',retries=0,problem_code=NULL,revision=revision+1
            WHERE tenant_id=@tenantId AND id=@snapshotId AND revision=@expected RETURNING {SnapshotColumns}
            """, new { tenantId, snapshotId, expected = input.ExpectedVersion }, ct));
        await SetDiscoveryAsync(tx, ct);
        await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "source.import.resume", snapshotId, "verified_object_reopen", ct);
        await (signals ?? new DurableWorkSignal()).PublishAndCommitAsync(tx, "import", ct);
        return row.View(engineer: true);
    }

    private async Task SetUploadFailedAsync(Guid tenantId, Guid actor, Guid id, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        var changed = await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE sources.snapshot SET state='Failed',problem_code='object_upload_unavailable',revision=revision+1
            WHERE tenant_id=@tenantId AND id=@id AND state='Receiving'
            """, new { tenantId, id }, ct));
        if (changed > 0) await AuditWriter.AppendAsync(tx, tenantId, actor, "source.upload.failed", id, "object_upload_unavailable", ct);
        await tx.CommitAsync(ct);
    }

    private static Task<SnapshotRow?> FindSnapshotAsync(ScopedTransaction tx, Guid id, CancellationToken ct) =>
        tx.Connection.QuerySingleOrDefaultAsync<SnapshotRow>(Cmd(tx, $"""
            SELECT {SnapshotColumns} FROM sources.snapshot WHERE tenant_id=@tenantId AND id=@id
            """, new { tenantId = tx.TenantId, id }, ct));

    internal static CommandDefinition Cmd(ScopedTransaction tx, string sql, object args, CancellationToken ct) =>
        new(sql, args, tx.Transaction, cancellationToken: ct);
    internal static async Task RequireActiveAsync(ScopedTransaction tx, CancellationToken ct)
    {
        if (!await IsActiveAsync(tx, ct))
            throw new SourceProblemException("tenant_inactive", 403);
    }
    internal static Task<bool> IsActiveAsync(ScopedTransaction tx, CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<bool>(Cmd(tx,
            "SELECT EXISTS(SELECT 1 FROM access.tenant WHERE id=@id AND status='Active')", new { id = tx.TenantId }, ct));
    internal static Task LockAdmissionAsync(ScopedTransaction tx, CancellationToken ct) =>
        tx.Connection.ExecuteAsync(Cmd(tx,
            "SELECT pg_advisory_xact_lock(hashtextextended('source-import:' || CAST(@tenant AS text),0))", new { tenant = tx.TenantId }, ct));

    internal static Task SetDiscoveryAsync(ScopedTransaction tx, CancellationToken ct) =>
        tx.Connection.ExecuteAsync(Cmd(tx, """
            DELETE FROM execution.work_discovery WHERE tenant_id=@tenant AND kind='import';
            INSERT INTO execution.work_discovery (tenant_id,kind,oldest_ready)
            SELECT @tenant,'import',min(greatest(created_at,coalesce(lease_until,created_at))) FROM sources.snapshot
            WHERE tenant_id=@tenant AND state IN ('Importing','Profiling')
            HAVING count(*) > 0;
            """, new { tenant = tx.TenantId }, ct));

    internal static string CleanLabel(string? input)
    {
        var value = input?.Trim();
        if (value is null || value.Length is < 1 or > 120 || value.Any(char.IsControl))
            throw new SourceProblemException("invalid_label", 400);
        return value;
    }

    internal static void ValidateReason(string? reason)
    {
        if (reason is null || reason.Trim().Length is < 1 or > 500 || reason.Any(char.IsControl))
            throw new SourceProblemException("reason_required", 400);
    }
}
