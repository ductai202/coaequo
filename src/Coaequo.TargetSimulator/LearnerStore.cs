using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Coaequo.TargetSimulator;

internal sealed record Preparation(long? TargetId, string? Rejection);
internal sealed record ApplyResult(TargetReceipt? Receipt, string? Rejection, bool Replay = false);

internal sealed class LearnerStore(NpgsqlDataSource db)
{
    private const string Schema = """
        CREATE SCHEMA IF NOT EXISTS simulator;
        CREATE TABLE IF NOT EXISTS simulator.target_namespace (
            id uuid PRIMARY KEY,
            strict_mode boolean NOT NULL,
            last_target_id bigint NOT NULL DEFAULT 122 CHECK (last_target_id >= 122)
        );
        CREATE TABLE IF NOT EXISTS simulator.route_alias (
            slug text PRIMARY KEY,
            namespace_id uuid NOT NULL REFERENCES simulator.target_namespace(id)
        );
        CREATE TABLE IF NOT EXISTS simulator.learner (
            namespace_id uuid NOT NULL REFERENCES simulator.target_namespace(id),
            target_id bigint NOT NULL,
            identity text NOT NULL,
            version bigint NOT NULL CHECK (version > 0),
            fields jsonb NOT NULL CHECK (jsonb_typeof(fields) = 'object'),
            visible boolean NOT NULL,
            payload_digest text NOT NULL CHECK (length(payload_digest) = 64),
            operation text NOT NULL CHECK (operation IN ('create', 'update')),
            expected_version bigint,
            replay_key text,
            PRIMARY KEY (namespace_id, target_id)
        );
        CREATE INDEX IF NOT EXISTS learner_identity_idx ON simulator.learner(namespace_id, identity, target_id);
        CREATE TABLE IF NOT EXISTS simulator.dispatch_observation (
            sequence_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            namespace_id uuid NOT NULL REFERENCES simulator.target_namespace(id),
            identity text NOT NULL,
            received_at timestamptz NOT NULL DEFAULT clock_timestamp()
        );
        CREATE INDEX IF NOT EXISTS dispatch_identity_idx ON simulator.dispatch_observation(namespace_id, identity);
        CREATE TABLE IF NOT EXISTS simulator.effect_receipt (
            sequence_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            namespace_id uuid NOT NULL,
            target_id bigint NOT NULL,
            identity text NOT NULL,
            version bigint NOT NULL,
            payload_digest text NOT NULL CHECK (length(payload_digest) = 64),
            expected_version bigint,
            operation text NOT NULL CHECK (operation IN ('create', 'update')),
            effect_key text NOT NULL,
            strict_mode boolean NOT NULL,
            committed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            replay_expires_at timestamptz,
            CHECK (strict_mode = (replay_expires_at IS NOT NULL)),
            FOREIGN KEY (namespace_id, target_id) REFERENCES simulator.learner (namespace_id, target_id),
            UNIQUE (namespace_id, target_id, version)
        );
        CREATE UNIQUE INDEX IF NOT EXISTS effect_strict_key_idx ON simulator.effect_receipt(namespace_id, effect_key)
            WHERE strict_mode;
        CREATE INDEX IF NOT EXISTS effect_identity_idx ON simulator.effect_receipt(namespace_id, identity);
        """;

    public async Task InitializeAsync(IEnumerable<TargetNamespace> namespaces, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var schema = Command(connection, transaction, "SELECT pg_advisory_xact_lock(82435091);\n" + Schema))
            await schema.ExecuteNonQueryAsync(ct);

        foreach (var ns in namespaces.OrderBy(ns => ns.Slug, StringComparer.Ordinal))
        {
            const string sql = """
                INSERT INTO simulator.target_namespace(id, strict_mode) VALUES(@ns, @strict) ON CONFLICT DO NOTHING;
                INSERT INTO simulator.route_alias(slug, namespace_id) VALUES(@slug, @ns) ON CONFLICT DO NOTHING;
                SELECT n.strict_mode = @strict AND a.namespace_id = @ns
                  FROM simulator.target_namespace n JOIN simulator.route_alias a ON a.slug = @slug WHERE n.id = @ns;
                """;
            await using var command = Command(connection, transaction, sql);
            command.Parameters.AddWithValue("ns", ns.Id);
            command.Parameters.AddWithValue("slug", ns.Slug);
            command.Parameters.AddWithValue("strict", ns.SupportsIdempotency);
            if (await command.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException("A simulator route cannot change its existing physical namespace or target mode.");
        }

        await transaction.CommitAsync(ct);
    }

    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        await using var command = db.CreateCommand("SELECT EXISTS (SELECT 1 FROM simulator.target_namespace);");
        return await command.ExecuteScalarAsync(ct) is true;
    }

    public async Task<Preparation> ObserveDispatchAsync(TargetNamespace ns, TargetWrite write, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var command = Command(connection, transaction, """
            INSERT INTO simulator.dispatch_observation(namespace_id, identity) VALUES(@ns, @identity);
            """))
        {
            AddScope(command, ns, write.Identity);
            await command.ExecuteNonQueryAsync(ct);
        }

        // Weak mode intentionally checks at intake only. A delayed receiver can still commit after this observation.
        var preparation = ns.SupportsIdempotency
            ? new Preparation(null, null)
            : await CheckPreconditionAsync(connection, transaction, ns, write, ct);
        await transaction.CommitAsync(ct);
        return preparation;
    }

    public async Task<ApplyResult> ApplyAsync(TargetNamespace ns, TargetWrite write, Preparation preparation, bool hide,
        int retentionSeconds, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Short per-namespace target transaction. No fault barrier or network call is taken while this lock is held.
        await using (var gate = Command(connection, transaction, "SELECT id FROM simulator.target_namespace WHERE id = @ns FOR UPDATE"))
        {
            gate.Parameters.AddWithValue("ns", ns.Id);
            if (await gate.ExecuteScalarAsync(ct) is null)
                throw new InvalidOperationException("Simulator target namespace not initialized.");
        }

        if (ns.SupportsIdempotency)
        {
            var existing = await FindStrictReceiptAsync(connection, transaction, ns, write, ct);
            if (existing is not null)
                return existing;
            preparation = await CheckPreconditionAsync(connection, transaction, ns, write, ct);
        }

        if (preparation.Rejection is { } rejection)
            return new ApplyResult(null, rejection);

        long targetId;
        long version;
        if (preparation.TargetId is { } existingId)
        {
            targetId = existingId;
            await using var update = Command(connection, transaction, """
                UPDATE simulator.learner SET
                  version = version + 1, fields = fields || @fields, visible = @visible,
                  payload_digest = @digest, operation = @operation, expected_version = @expected, replay_key = @replay
                WHERE namespace_id = @ns AND target_id = @target AND identity = @identity
                RETURNING version;
                """);
            AddWrite(update, ns, write, hide);
            update.Parameters.AddWithValue("target", targetId);
            if (await update.ExecuteScalarAsync(ct) is not long next)
                throw new InvalidOperationException("Synthetic target record disappeared during a write.");
            version = next;
        }
        else
        {
            await using (var allocate = Command(connection, transaction, """
                UPDATE simulator.target_namespace SET last_target_id = last_target_id + 1 WHERE id = @ns RETURNING last_target_id;
                """))
            {
                allocate.Parameters.AddWithValue("ns", ns.Id);
                targetId = (long)(await allocate.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Simulator namespace not initialized."));
            }

            await using var insert = Command(connection, transaction, """
                INSERT INTO simulator.learner(namespace_id,target_id,identity,version,fields,visible,payload_digest,operation,expected_version,replay_key)
                VALUES(@ns,@target,@identity,1,@fields,@visible,@digest,@operation,@expected,@replay);
                """);
            AddWrite(insert, ns, write, hide);
            insert.Parameters.AddWithValue("target", targetId);
            await insert.ExecuteNonQueryAsync(ct);
            version = 1;
        }

        await using (var history = Command(connection, transaction, """
            INSERT INTO simulator.effect_receipt(namespace_id,target_id,identity,version,payload_digest,expected_version,operation,effect_key,
                strict_mode,replay_expires_at)
            VALUES(@ns,@target,@identity,@version,@digest,@expected,@operation,@key,@strict,
                CASE WHEN @strict THEN clock_timestamp() + make_interval(secs => @retention) ELSE NULL END);
            """))
        {
            AddScope(history, ns, write.Identity);
            history.Parameters.AddWithValue("target", targetId);
            history.Parameters.AddWithValue("version", version);
            AddExpectation(history, write);
            history.Parameters.AddWithValue("key", write.Key);
            history.Parameters.AddWithValue("strict", ns.SupportsIdempotency);
            history.Parameters.AddWithValue("retention", (double)retentionSeconds);
            await history.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new ApplyResult(new TargetReceipt(ns.Id, write.Identity, FormatId(targetId), version,
            write.PayloadDigest, write.ExpectedVersion, write.Operation, write.Key), null);
    }

    public async Task<TargetLookup> LookupAsync(TargetNamespace ns, string identity, CancellationToken ct)
    {
        await using var command = db.CreateCommand("""
            SELECT learner.target_id, learner.version, learner.fields, learner.payload_digest, learner.operation,
                   learner.expected_version, learner.replay_key, learner.visible,
                   coalesce(learner.visible_count,0), coalesce(learner.any_hidden,false),
                   EXISTS (SELECT 1 FROM simulator.dispatch_observation WHERE namespace_id = @ns AND identity = @identity)
            FROM (SELECT 1) snapshot
            LEFT JOIN LATERAL (
                SELECT target_id, version, fields, payload_digest, operation, expected_version, replay_key, visible,
                       count(*) FILTER (WHERE visible) OVER () AS visible_count, bool_or(NOT visible) OVER () AS any_hidden
                FROM simulator.learner WHERE namespace_id = @ns AND identity = @identity
                ORDER BY visible DESC, target_id LIMIT 16
            ) learner ON true
            ORDER BY learner.visible DESC, learner.target_id;
            """);
        AddScope(command, ns, identity);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var records = new List<TargetRecord>();
        long numberVisible = 0;
        var anyHidden = false;
        var anyDispatch = false;
        while (await reader.ReadAsync(ct))
        {
            numberVisible = reader.GetInt64(8);
            anyHidden = reader.GetBoolean(9);
            anyDispatch = reader.GetBoolean(10);
            if (reader.IsDBNull(0) || !reader.GetBoolean(7))
                continue;
            using var fields = JsonDocument.Parse(reader.GetString(2));
            records.Add(new TargetRecord(FormatId(reader.GetInt64(0)), reader.GetInt64(1), reader.GetString(3), fields.RootElement.Clone(),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        var proof = numberVisible switch
        {
            >= 2 => "duplicate",
            _ when anyHidden => "inconclusive",
            1 => "found",
            // Virgin weak-target identities provide only an observed absence at this statement snapshot.
            _ when ns.SupportsIdempotency || !anyDispatch => "absentAtRead",
            _ => "inconclusive"
        };
        return new TargetLookup(ns.Id, identity, proof, ProvesNoPendingCommit: false, FencesOldDispatchers: false, records);
    }

    public async Task<TargetStats> StatsAsync(TargetNamespace ns, string identity, CancellationToken ct)
    {
        await using var command = db.CreateCommand("""
            SELECT
              (SELECT count(*) FROM simulator.dispatch_observation WHERE namespace_id = @ns AND identity = @identity),
              (SELECT count(*) FROM simulator.effect_receipt WHERE namespace_id = @ns AND identity = @identity),
              (SELECT count(*) FROM simulator.learner WHERE namespace_id = @ns AND identity = @identity);
            """);
        AddScope(command, ns, identity);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException("Could not observe simulator counts.");
        return new TargetStats(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    public async Task<int> RevealAsync(TargetNamespace ns, string identity, CancellationToken ct)
    {
        await using var command = db.CreateCommand("""
            UPDATE simulator.learner SET visible = true WHERE namespace_id = @ns AND identity = @identity AND NOT visible;
            """);
        AddScope(command, ns, identity);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Preparation> CheckPreconditionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TargetNamespace ns, TargetWrite write, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, """
            SELECT target_id, version FROM simulator.learner WHERE namespace_id = @ns AND identity = @identity
            ORDER BY target_id LIMIT 2;
            """);
        AddScope(command, ns, write.Identity);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new Preparation(null, write.ExpectedVersion is null ? null : "precondition_failed");

        var target = reader.GetInt64(0);
        var version = reader.GetInt64(1);
        if (await reader.ReadAsync(ct))
            return new Preparation(null, "duplicate_identity");
        return version == write.ExpectedVersion ? new Preparation(target, null) : new Preparation(null, "precondition_failed");
    }

    private static async Task<ApplyResult?> FindStrictReceiptAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TargetNamespace ns, TargetWrite write, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, """
            SELECT identity,target_id,version,payload_digest,expected_version,operation,replay_expires_at > clock_timestamp()
            FROM simulator.effect_receipt WHERE namespace_id=@ns AND effect_key=@key AND strict_mode;
            """);
        command.Parameters.AddWithValue("ns", ns.Id);
        command.Parameters.AddWithValue("key", write.Key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var identity = reader.GetString(0);
        var digest = reader.GetString(3);
        long? expected = reader.IsDBNull(4) ? null : reader.GetInt64(4);
        if (identity != write.Identity || digest != write.PayloadDigest || expected != write.ExpectedVersion || reader.GetString(5) != write.Operation)
            return new ApplyResult(null, "key_payload_mismatch");
        if (!reader.GetBoolean(6))
            return new ApplyResult(null, "idempotency_key_expired");
        return new ApplyResult(new TargetReceipt(ns.Id, identity, FormatId(reader.GetInt64(1)), reader.GetInt64(2),
            digest, expected, write.Operation, write.Key), null, Replay: true);
    }

    private static string FormatId(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql) =>
        new(sql, connection, transaction);

    private static void AddScope(NpgsqlCommand command, TargetNamespace ns, string identity)
    {
        command.Parameters.AddWithValue("ns", ns.Id);
        command.Parameters.AddWithValue("identity", identity);
    }

    private static void AddExpectation(NpgsqlCommand command, TargetWrite write)
    {
        command.Parameters.AddWithValue("digest", write.PayloadDigest);
        command.Parameters.AddWithValue("operation", write.Operation);
        command.Parameters.AddWithValue("expected", NpgsqlDbType.Bigint, (object?)write.ExpectedVersion ?? DBNull.Value);
    }

    private static void AddWrite(NpgsqlCommand command, TargetNamespace ns, TargetWrite write, bool hide)
    {
        AddScope(command, ns, write.Identity);
        AddExpectation(command, write);
        command.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, write.PayloadJson);
        command.Parameters.AddWithValue("visible", !hide);
        command.Parameters.AddWithValue("replay", NpgsqlDbType.Text, ns.SupportsIdempotency ? write.Key : DBNull.Value);
    }
}
