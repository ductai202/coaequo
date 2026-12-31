
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Amazon.Runtime;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using Npgsql;
using NpgsqlTypes;
using static Coaequo.Modules.Sources.Application.SourcesService;

namespace Coaequo.Modules.Sources.Application;

// Tests can stop the process after a committed checkpoint, not in a database transaction.
public interface IImportCheckpointObserver
{
    Task SavedAsync(Guid snapshotId, long row, CancellationToken ct);
}

public sealed class ImportJobHandler(Store store, IRawObjectStore objects, ImportLimits limits,
    IImportCheckpointObserver? observer = null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Claim(Guid Id, Guid Actor, string Status, string Sha256, long Size, string Encoding,
        string Delimiter, int ParserVersion, long Checkpoint, string? SchemaDigest, string? SourceSystem, string? EntityKind);
    private sealed record Parsed(long Row, string? ExternalId, long? SourceVersion,
        string? Hash, string? Payload, string? Formats, string? Problem,
        string? NaturalIdentity = null, string? IdentityProblem = null);
    private sealed class LeaseLostException : Exception;

    public async Task<bool> ProcessOneAsync(Guid tenantId, CancellationToken ct)
    {
        Guid lease = Guid.NewGuid();
        var claim = await ClaimAsync(tenantId, lease, ct);
        if (claim is null)
            return false;
        try
        {
            if (claim.ParserVersion != CsvStream.ParserVersion)
                throw new CsvImportException("csv_parser_revision_mismatch");
            if (claim.Status == "Importing")
            {
                await using var raw = await objects.GetVerifiedAsync(tenantId, claim.Id, claim.Size, claim.Sha256, ct);
                await ParseAsync(tenantId, claim, lease, raw.ResetStream(), ct);
            }
            await ProfileAndSealAsync(tenantId, claim, lease, ct);
        }
        catch (LeaseLostException)
        {
            // A worker whose lease is no longer current must not commit any status, rows, or profile.
        }
        catch (CsvImportException ex)
        {
            await FailAsync(tenantId, claim, lease, ex.Code, transient: false, ct);
        }
        catch (Exception ex) when (ex is AmazonServiceException or HttpRequestException or IOException or TimeoutException)
        {
            await FailAsync(tenantId, claim, lease, "object_read_unavailable", transient: true, ct);
        }
        return true;
    }

    private async Task<Claim?> ClaimAsync(Guid tenantId, Guid lease, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        if (!await IsActiveAsync(tx, ct))
            return null;
        var claim = await tx.Connection.QuerySingleOrDefaultAsync<Claim>(Cmd(tx, """
            WITH next AS (
                SELECT id FROM sources.snapshot WHERE tenant_id=@tenantId AND state IN ('Importing','Profiling')
                    AND (lease_until IS NULL OR lease_until <= clock_timestamp())
                ORDER BY created_at,id FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE sources.snapshot s SET lease_token=@lease,lease_until=clock_timestamp()+interval '5 minutes'
            FROM next WHERE s.tenant_id=@tenantId AND s.id=next.id
            RETURNING s.id,s.requested_by AS Actor,s.state AS Status,s.content_hash AS Sha256,s.content_length AS Size,
                s.encoding AS Encoding,s.delimiter AS Delimiter,s.parser_version AS ParserVersion,
                s.checkpoint_row AS Checkpoint,s.schema_digest AS SchemaDigest,
                s.source_system AS SourceSystem,s.entity_kind AS EntityKind
            """, new { tenantId, lease }, ct));
        if (claim is not null)
        {
            await SetDiscoveryAsync(tx, ct);
            await tx.CommitAsync(ct);
        }
        return claim;
    }

    private async Task ParseAsync(Guid tenantId, Claim claim, Guid lease, Stream stream, CancellationToken ct)
    {
        var declaration = SourceDeclaration.Parse(claim.SourceSystem, claim.EntityKind);
        if ((claim.SourceSystem is not null || claim.EntityKind is not null) && declaration is null)
            throw new CsvImportException("snapshot_source_provenance_invalid");
        string[]? fields = null;
        string[]? ordered = null;
        var checkpoint = claim.Checkpoint;
        var batch = new List<Parsed>(limits.PageLimit);
        var bufferedCharacters = 0;
        long lastRead = 1;
        await foreach (var record in CsvStream.ReadAsync(stream, new(claim.Encoding, claim.Delimiter[0]), ct))
        {
            lastRead = record.RowNumber;
            if (record.RowNumber == 1)
            {
                fields = record.Cells.ToArray();
                if (declaration is { } typed && EntityIdentityProjector.RequiredHeaders(typed)
                    .Any(required => !fields.Contains(required, StringComparer.Ordinal)))
                {
                    throw new CsvImportException("typed_csv_identity_header_required");
                }
                ordered = fields.Order(StringComparer.Ordinal).ToArray();
                var digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields, Json)));
                await EnsureHeaderAsync(tenantId, claim, lease, fields, digest, ct);
                continue;
            }
            if (record.RowNumber <= checkpoint)
                continue;
            if (record.RowNumber > ImportLimits.MaxRows + 1)
                throw new CsvImportException("csv_row_limit");
            var parsed = Parse(record, fields!, ordered!, declaration);
            batch.Add(parsed);
            bufferedCharacters += (parsed.Payload?.Length ?? 0) + (parsed.Formats?.Length ?? 0);
            // Bound retained batch payload even when allowed rows individually approach the record cap.
            if (batch.Count != limits.PageLimit && bufferedCharacters < 2 * 1024 * 1024)
                continue;
            checkpoint = await SaveBatchAsync(tenantId, claim, lease, checkpoint, batch, ct);
            batch.Clear();
            bufferedCharacters = 0;
        }
        if (batch.Count > 0)
            checkpoint = await SaveBatchAsync(tenantId, claim, lease, checkpoint, batch, ct);
        if (lastRead != checkpoint)
            throw new CsvImportException("snapshot_checkpoint_mismatch");
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        await EnsureLeaseAsync(tx, claim.Id, lease, "Importing", ct);
        var changed = await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE sources.snapshot SET state='Profiling',problem_code=NULL,revision=revision+1
            WHERE tenant_id=@tenantId AND id=@id AND checkpoint_row=@checkpoint
            """, new { tenantId, id = claim.Id, checkpoint }, ct));
        if (changed != 1)
            throw new LeaseLostException();
        await tx.CommitAsync(ct);
    }

    private static Parsed Parse(CsvRecord row, string[] fields, string[] ordered, SourceDeclaration? declaration)
    {
        if (row.Problem is not null || row.Cells.Count > fields.Length)
            return new(row.RowNumber, null, null, null, null, null, row.Problem ?? "csv_extra_columns");

        var cells = new Dictionary<string, SourceValue>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Length; i++)
            cells.Add(fields[i], i < row.Cells.Count ? SourceValue.FromCell(row.Cells[i]) : SourceValue.Missing);

        var canonical = new Dictionary<string, SourceValue>(StringComparer.Ordinal);
        var formats = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in ordered)
        {
            var value = cells[key];
            canonical.Add(key, value);
            if (value.Kind == SourceValueKind.Value && value.Text is not null)
                formats.Add(key, ProfileClassifier.Classify(value.Text));
        }
        var payload = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        string? external = cells.GetValueOrDefault("tms_id") is { Kind: SourceValueKind.Value, Text: { } id }
            && id.Trim() is { Length: > 0 and <= 128 } ? id.Trim() : null;
        var projection = declaration is { } typed ? EntityIdentityProjector.Project(typed, cells) : null;
        if (projection is not null)
            external = projection.ExternalId;
        string? versionText = cells.GetValueOrDefault("source_version") is { Kind: SourceValueKind.Value } version
            ? version.Text : null;
        long? sourceVersion = long.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var versionValue) && versionValue > 0
            ? versionValue : null;
        return new(row.RowNumber, external, sourceVersion, Convert.ToHexStringLower(SHA256.HashData(payload)),
            System.Text.Encoding.UTF8.GetString(payload), JsonSerializer.Serialize(formats, Json), null,
            projection?.NaturalIdentity, projection?.IdentityProblem);
    }

    private async Task EnsureHeaderAsync(Guid tenantId, Claim claim, Guid lease, string[] fields, string digest, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        await EnsureLeaseAsync(tx, claim.Id, lease, "Importing", ct);
        if (claim.SchemaDigest is not null)
        {
            if (!string.Equals(claim.SchemaDigest, digest, StringComparison.Ordinal))
                throw new CsvImportException("snapshot_schema_mismatch");
            return;
        }
        var added = await tx.Connection.ExecuteAsync(Cmd(tx, """
            INSERT INTO sources.schema_field(tenant_id,snapshot_id,ordinal,name)
            SELECT @tenantId,@id,CAST(ordinality AS integer)-1,name
            FROM unnest(CAST(@fields AS text[])) WITH ORDINALITY AS f(name,ordinality)
            """, new { tenantId, id = claim.Id, fields }, ct));
        if (added != fields.Length)
            throw new CsvImportException("snapshot_schema_mismatch");
        await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE sources.snapshot SET schema_digest=@digest,revision=revision+1
            WHERE tenant_id=@tenantId AND id=@id AND schema_digest IS NULL
            """, new { tenantId, id = claim.Id, digest }, ct));
        await tx.CommitAsync(ct);
    }

    private async Task<long> SaveBatchAsync(Guid tenantId, Claim claim, Guid lease, long checkpoint,
        List<Parsed> rows, CancellationToken ct)
    {
        var newCheckpoint = rows[^1].Row;
        if (rows[0].Row != checkpoint + 1 || newCheckpoint - checkpoint != rows.Count)
            throw new CsvImportException("snapshot_checkpoint_mismatch");
        await using (var tx = await store.OpenAsync(tenantId, ct))
        {
            await LockAdmissionAsync(tx, ct);
            await EnsureLeaseAsync(tx, claim.Id, lease, "Importing", ct);
            await tx.Connection.ExecuteAsync(Cmd(tx, """
                CREATE TEMP TABLE import_staging(
                    row_number bigint NOT NULL, external_id text, source_version bigint,
                    content_hash text, payload jsonb, formats jsonb, problem_code text,
                    natural_identity text, identity_problem text
                ) ON COMMIT DROP;
                """, new { }, ct));
            await using (var copy = await tx.Connection.BeginBinaryImportAsync("""
                COPY pg_temp.import_staging(row_number,external_id,source_version,content_hash,payload,formats,problem_code,natural_identity,identity_problem)
                FROM STDIN (FORMAT BINARY)
                """, ct))
            {
                foreach (var row in rows)
                {
                    await copy.StartRowAsync(ct);
                    await copy.WriteAsync(row.Row, NpgsqlDbType.Bigint, ct);
                    await WriteTextAsync(copy, row.ExternalId, NpgsqlDbType.Text, ct);
                    if (row.SourceVersion is long v)
                        await copy.WriteAsync(v, NpgsqlDbType.Bigint, ct);
                    else
                        await copy.WriteNullAsync(ct);
                    await WriteTextAsync(copy, row.Hash, NpgsqlDbType.Text, ct);
                    await WriteTextAsync(copy, row.Payload, NpgsqlDbType.Jsonb, ct);
                    await WriteTextAsync(copy, row.Formats, NpgsqlDbType.Jsonb, ct);
                    await WriteTextAsync(copy, row.Problem, NpgsqlDbType.Text, ct);
                    await WriteTextAsync(copy, row.NaturalIdentity, NpgsqlDbType.Text, ct);
                    await WriteTextAsync(copy, row.IdentityProblem, NpgsqlDbType.Text, ct);
                }
                if (await copy.CompleteAsync(ct) != (ulong)rows.Count)
                    throw new CsvImportException("import_staging_accounting_failed");
            }
            var added = await tx.Connection.ExecuteAsync(Cmd(tx, """
                INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats,
                    natural_identity,identity_problem)
                SELECT @tenantId,@id,row_number,external_id,source_version,content_hash,payload,formats,
                    natural_identity,identity_problem
                FROM pg_temp.import_staging WHERE problem_code IS NULL;
                INSERT INTO sources.rejected_row(tenant_id,snapshot_id,row_number,problem_code)
                SELECT @tenantId,@id,row_number,problem_code FROM pg_temp.import_staging WHERE problem_code IS NOT NULL;
                """, new { tenantId, id = claim.Id }, ct));
            if (added != rows.Count)
                throw new CsvImportException("import_staging_accounting_failed");
            var accepted = rows.Count(x => x.Problem is null);
            var changed = await tx.Connection.ExecuteAsync(Cmd(tx, """
                UPDATE sources.snapshot SET checkpoint_row=@newCheckpoint,read_count=read_count+@total,
                    accepted_count=accepted_count+@accepted,rejected_count=rejected_count+@rejected,
                    lease_until=clock_timestamp()+interval '5 minutes',revision=revision+1
                WHERE tenant_id=@tenantId AND id=@id AND checkpoint_row=@checkpoint AND lease_token=@lease AND lease_until>clock_timestamp()
                """, new { tenantId, id = claim.Id, checkpoint, newCheckpoint, total = rows.Count,
                accepted, rejected = rows.Count - accepted, lease }, ct));
            if (changed != 1)
                throw new LeaseLostException();
            await SetDiscoveryAsync(tx, ct);
            await tx.CommitAsync(ct);
        }
        if (observer is not null)
            await observer.SavedAsync(claim.Id, newCheckpoint, ct);
        return newCheckpoint;
    }

    private static async ValueTask WriteTextAsync(NpgsqlBinaryImporter copy, string? value, NpgsqlDbType type, CancellationToken ct)
    {
        if (value is null)
            await copy.WriteNullAsync(ct);
        else
            await copy.WriteAsync(value, type, ct);
    }

    private async Task ProfileAndSealAsync(Guid tenantId, Claim claim, Guid lease, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        await EnsureLeaseAsync(tx, claim.Id, lease, "Profiling", ct);
        long actual = await tx.Connection.ExecuteScalarAsync<long>(Cmd(tx, """
            SELECT count(*) FROM sources.source_record WHERE tenant_id=@tenantId AND snapshot_id=@id
            """, new { tenantId, id = claim.Id }, ct));
        var read = await tx.Connection.QuerySingleAsync<(long Accepted, long Rejected)>(Cmd(tx, """
            SELECT accepted_count,rejected_count FROM sources.snapshot WHERE tenant_id=@tenantId AND id=@id
            """, new { tenantId, id = claim.Id }, ct));
        var rejected = await tx.Connection.ExecuteScalarAsync<long>(Cmd(tx, """
            SELECT count(*) FROM sources.rejected_row WHERE tenant_id=@tenantId AND snapshot_id=@id
            """, new { tenantId, id = claim.Id }, ct));
        if (read.Accepted != actual || read.Rejected != rejected)
            throw new CsvImportException("snapshot_accounting_failed");

        var added = await tx.Connection.ExecuteAsync(new CommandDefinition("""
            WITH measures AS (
                SELECT p.key AS name,
                    count(*) FILTER (WHERE p.value->>'kind'='0') AS missing,
                    count(*) FILTER (WHERE p.value->>'kind'='1') AS nulls,
                    count(*) FILTER (WHERE p.value->>'kind'='2') AS empties,
                    count(*) FILTER (WHERE p.value->>'kind'='3') AS placeholders,
                    count(*) FILTER (WHERE p.value->>'kind'='4') AS vals,
                    count(DISTINCT p.value->>'text') FILTER (WHERE p.value->>'kind'='4') AS distincts,
                    min(r.formats->>p.key) AS min_format, max(r.formats->>p.key) AS max_format,
                    bool_or(r.formats->>p.key='AmbiguousDate') AS ambiguous, bool_or(r.formats->>p.key='Whitespace') AS whitespace
                FROM sources.source_record r CROSS JOIN LATERAL jsonb_each(r.payload) p
                WHERE r.tenant_id=@tenantId AND r.snapshot_id=@id GROUP BY p.key
            )
            INSERT INTO sources.field_profile(tenant_id,snapshot_id,ordinal,data_type,missing_count,
                null_count,empty_count,placeholder_count,value_count,distinct_count,candidate_key,classified_personal)
            SELECT @tenantId,@id,f.ordinal,
                CASE WHEN m.ambiguous THEN 'AmbiguousDate'
                     WHEN m.min_format=m.max_format THEN m.min_format
                     WHEN m.min_format IS NULL THEN 'Text' ELSE 'Mixed' END,
                coalesce(m.missing,0),coalesce(m.nulls,0),coalesce(m.empties,0),
                coalesce(m.placeholders,0),coalesce(m.vals,0),coalesce(m.distincts,0),
                coalesce(@actual > 0 AND m.vals=@actual AND m.distincts=@actual AND NOT coalesce(m.whitespace,false),false),true
            FROM sources.schema_field f LEFT JOIN measures m ON m.name=f.name
            WHERE f.tenant_id=@tenantId AND f.snapshot_id=@id
                AND coalesce(m.missing+m.nulls+m.empties+m.placeholders+m.vals,0)=@actual
            """, new { tenantId, id = claim.Id, actual }, tx.Transaction, commandTimeout: 120, cancellationToken: ct));

        var schema = await tx.Connection.ExecuteScalarAsync<int>(Cmd(tx, """
            SELECT count(*)::int FROM sources.schema_field WHERE tenant_id=@tenantId AND snapshot_id=@id
            """, new { tenantId, id = claim.Id }, ct));
        if (added != schema || schema < 2)
            throw new CsvImportException("snapshot_profile_incomplete");
        // Check again after potentially expensive profiling, before committing the sealed transition.
        await EnsureLeaseAsync(tx, claim.Id, lease, "Profiling", ct);
        await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE sources.snapshot SET state='Sealed',sealed_at=clock_timestamp(),revision=revision+1,
                lease_token=NULL,lease_until=NULL,problem_code=NULL
            WHERE tenant_id=@tenantId AND id=@id
            """, new { tenantId, id = claim.Id }, ct));
        await SetDiscoveryAsync(tx, ct);
        await AuditWriter.AppendAsync(tx, tenantId, claim.Actor, "source.snapshot.sealed", claim.Id, "accounting_verified", ct);
        await tx.CommitAsync(ct);
    }

    private static async Task EnsureLeaseAsync(ScopedTransaction tx, Guid id, Guid lease, string state, CancellationToken ct)
    {
        if (!await IsActiveAsync(tx, ct))
            throw new LeaseLostException();
        var owns = await tx.Connection.QuerySingleOrDefaultAsync<Guid?>(Cmd(tx, """
            SELECT id FROM sources.snapshot WHERE tenant_id=@tenant AND id=@id AND state=@state
                AND lease_token=@lease AND lease_until > clock_timestamp() FOR UPDATE
            """, new { tenant = tx.TenantId, id, state, lease }, ct));
        if (owns != id)
            throw new LeaseLostException();
    }

    private async Task FailAsync(Guid tenantId, Claim claim, Guid lease, string error, bool transient, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        await LockAdmissionAsync(tx, ct);
        var changed = await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE sources.snapshot SET
                state=CASE WHEN @transient AND retries<2 THEN state ELSE 'Failed' END,
                lease_until=CASE WHEN @transient AND retries<2 THEN clock_timestamp()+make_interval(secs => power(2,retries)) ELSE NULL END,
                lease_token=CASE WHEN @transient AND retries<2 THEN lease_token ELSE NULL END,
                retries=retries+1,revision=revision+1,problem_code=@error
            WHERE tenant_id=@tenantId AND id=@id AND state IN ('Importing','Profiling') AND lease_token=@lease
                AND lease_until > clock_timestamp()
            """, new { tenantId, id = claim.Id, error, transient, lease }, ct));
        if (changed != 0)
        {
            await SetDiscoveryAsync(tx, ct);
            await AuditWriter.AppendAsync(tx, tenantId, claim.Actor, "source.import.interrupted", claim.Id, error, ct);
            await tx.CommitAsync(ct);
        }
    }
}
