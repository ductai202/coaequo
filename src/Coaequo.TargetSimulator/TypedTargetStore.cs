using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Coaequo.TargetSimulator;

internal sealed record TypedApplyResult(TypedTargetReceipt? Receipt, string? Rejection, bool Replay = false);

internal sealed class TypedTargetStore(NpgsqlDataSource database)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS simulator.typed_entity (
            namespace_id uuid NOT NULL REFERENCES simulator.target_namespace(id),
            entity_kind text NOT NULL CHECK (entity_kind IN ('course','enrollment')),
            identity text NOT NULL CHECK (identity ~ '^[A-F0-9]{64}$'),
            target_id bigint NOT NULL CHECK (target_id > 0),
            version bigint NOT NULL CHECK (version > 0),
            fields jsonb NOT NULL CHECK (jsonb_typeof(fields) = 'object'),
            payload_digest text NOT NULL CHECK (payload_digest ~ '^[a-f0-9]{64}$'),
            operation text NOT NULL CHECK (operation IN ('create','update')),
            expected_version bigint CHECK (expected_version > 0),
            effect_key text NOT NULL,
            CHECK ((operation = 'create') = (expected_version IS NULL)),
            PRIMARY KEY (namespace_id, entity_kind, identity),
            UNIQUE (namespace_id, target_id),
            UNIQUE (namespace_id, entity_kind, identity, target_id)
        );
        CREATE TABLE IF NOT EXISTS simulator.typed_effect_receipt (
            namespace_id uuid NOT NULL,
            entity_kind text NOT NULL,
            identity text NOT NULL,
            target_id bigint NOT NULL,
            version bigint NOT NULL CHECK (version > 0),
            payload_digest text NOT NULL CHECK (payload_digest ~ '^[a-f0-9]{64}$'),
            expected_version bigint CHECK (expected_version > 0),
            operation text NOT NULL CHECK (operation IN ('create','update')),
            effect_key text NOT NULL,
            committed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            replay_expires_at timestamptz NOT NULL,
            CHECK ((operation = 'create') = (expected_version IS NULL)),
            PRIMARY KEY (namespace_id, effect_key),
            UNIQUE (namespace_id, entity_kind, identity, version),
            FOREIGN KEY (namespace_id, entity_kind, identity, target_id)
                REFERENCES simulator.typed_entity(namespace_id, entity_kind, identity, target_id)
        );
        """;

    public async Task InitializeAsync(CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Same schema-initialization lock used by V1; existing tables and receipts are untouched.
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(82435091);\n" + Schema, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<TypedTargetLookup> LookupAsync(TargetNamespace ns, string kind, string identity, CancellationToken ct)
    {
        await using var command = database.CreateCommand("""
            SELECT target_id,version,fields,payload_digest,operation,expected_version,effect_key
            FROM simulator.typed_entity WHERE namespace_id=@ns AND entity_kind=@kind AND identity=@identity
            """);
        AddScope(command, ns, kind, identity);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new TypedTargetLookup(ns.Id, kind, identity, "absentAtRead", false, false, []);

        using var fields = JsonDocument.Parse(reader.GetString(2));
        var record = new TargetRecord(Id(reader.GetInt64(0)), reader.GetInt64(1), reader.GetString(3),
            fields.RootElement.Clone(), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.GetString(6));
        return new TypedTargetLookup(ns.Id, kind, identity, "found", false, false, [record]);
    }

    public async Task<TypedApplyResult> ApplyAsync(TargetNamespace ns, TypedTargetWrite write, int retentionSeconds, CancellationToken ct)
    {
        if (!ns.SupportsIdempotency)
            return new TypedApplyResult(null, UnsupportedWrite(write.EntityKind));

        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // V1 learner writes take this very same namespace lock. No fault wait or remote I/O occurs
        // while holding it: parent version/visibility proof, child precondition, record and receipt are atomic.
        await using (var gate = new NpgsqlCommand("""
            SELECT strict_mode FROM simulator.target_namespace WHERE id=@ns FOR UPDATE
            """, connection, transaction))
        {
            gate.Parameters.AddWithValue("ns", ns.Id);
            if (await gate.ExecuteScalarAsync(ct) is not true)
                return new TypedApplyResult(null, UnsupportedWrite(write.EntityKind));
        }

        // Replay is historical proof, not authorization to apply this operation again.
        // It remains an exact immutable receipt even if a parent or the record changed since commit.
        var previous = await FindReceiptAsync(connection, transaction, ns, write, ct);
        if (previous is not null)
            return previous;

        if (write.EntityKind == TypedTargetWire.Enrollment
            && !await ParentPreconditionsAsync(connection, transaction, ns, write.Learner, write.Course, ct))
            return new TypedApplyResult(null, "parent_precondition_failed");

        var current = await FindCurrentAsync(connection, transaction, ns, write, ct);
        if (current?.Version != write.Intent.ExpectedVersion)
            return new TypedApplyResult(null, "precondition_failed");

        long targetId;
        long version;
        if (current is null)
        {
            await using (var allocate = new NpgsqlCommand("""
                UPDATE simulator.target_namespace SET last_target_id=last_target_id+1 WHERE id=@ns
                RETURNING last_target_id
                """, connection, transaction))
            {
                allocate.Parameters.AddWithValue("ns", ns.Id);
                targetId = (long)(await allocate.ExecuteScalarAsync(ct)
                    ?? throw new InvalidOperationException("Simulator namespace not initialized."));
            }
            await using var insert = new NpgsqlCommand("""
                INSERT INTO simulator.typed_entity(namespace_id,entity_kind,identity,target_id,version,
                    fields,payload_digest,operation,expected_version,effect_key)
                VALUES(@ns,@kind,@identity,@target,1,@fields,@digest,@operation,@expected,@key)
                """, connection, transaction);
            AddIntent(insert, ns, write);
            insert.Parameters.AddWithValue("target", targetId);
            insert.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, write.Intent.PayloadJson);
            await insert.ExecuteNonQueryAsync(ct);
            version = 1;
        }
        else
        {
            targetId = current.TargetId;
            await using var update = new NpgsqlCommand("""
                UPDATE simulator.typed_entity SET version=version+1, fields=@fields, payload_digest=@digest,
                    operation=@operation, expected_version=@expected, effect_key=@key
                WHERE namespace_id=@ns AND entity_kind=@kind AND identity=@identity
                    AND target_id=@target AND version=@expected
                RETURNING version
                """, connection, transaction);
            AddIntent(update, ns, write);
            update.Parameters.AddWithValue("target", targetId);
            update.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, write.Intent.PayloadJson);
            if (await update.ExecuteScalarAsync(ct) is not long next)
                return new TypedApplyResult(null, "precondition_failed");
            version = next;
        }

        await using (var receipt = new NpgsqlCommand("""
            INSERT INTO simulator.typed_effect_receipt(namespace_id,entity_kind,identity,target_id,version,
                payload_digest,expected_version,operation,effect_key,replay_expires_at)
            VALUES(@ns,@kind,@identity,@target,@version,@digest,@expected,@operation,@key,
                clock_timestamp()+make_interval(secs=>@retention))
            """, connection, transaction))
        {
            AddIntent(receipt, ns, write);
            receipt.Parameters.AddWithValue("target", targetId);
            receipt.Parameters.AddWithValue("version", version);
            receipt.Parameters.AddWithValue("retention", (double)retentionSeconds);
            await receipt.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new TypedApplyResult(Receipt(ns, write, targetId, version), null);
    }

    private static async Task<bool> ParentPreconditionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TargetNamespace ns, TypedParent? learner, TypedParent? course, CancellationToken ct)
    {
        if (learner is null || course is null || learner.CanonicalNamespaceId != ns.Id || course.CanonicalNamespaceId != ns.Id)
            return false;
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT count(*)=1 AND coalesce(bool_and(visible AND target_id=@learnerTarget AND version=@learnerVersion),false)
                    FROM simulator.learner WHERE namespace_id=@ns AND identity=@learner)
                AND EXISTS (SELECT 1 FROM simulator.typed_entity WHERE namespace_id=@ns AND entity_kind='course'
                    AND identity=@course AND target_id=@courseTarget AND version=@courseVersion)
            """, connection, transaction);
        command.Parameters.AddWithValue("ns", ns.Id);
        command.Parameters.AddWithValue("learner", learner.Identity);
        command.Parameters.AddWithValue("learnerTarget", learner.TargetId);
        command.Parameters.AddWithValue("learnerVersion", learner.TargetVersion);
        command.Parameters.AddWithValue("course", course.Identity);
        command.Parameters.AddWithValue("courseTarget", course.TargetId);
        command.Parameters.AddWithValue("courseVersion", course.TargetVersion);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private static async Task<Current?> FindCurrentAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TargetNamespace ns, TypedTargetWrite write, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT target_id,version FROM simulator.typed_entity
            WHERE namespace_id=@ns AND entity_kind=@kind AND identity=@identity
            """, connection, transaction);
        AddScope(command, ns, write.EntityKind, write.Intent.Identity);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new Current(reader.GetInt64(0), reader.GetInt64(1)) : null;
    }

    private static async Task<TypedApplyResult?> FindReceiptAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        TargetNamespace ns, TypedTargetWrite write, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT entity_kind,identity,target_id,version,payload_digest,expected_version,operation,
                replay_expires_at>clock_timestamp()
            FROM simulator.typed_effect_receipt WHERE namespace_id=@ns AND effect_key=@key
            """, connection, transaction);
        command.Parameters.AddWithValue("ns", ns.Id);
        command.Parameters.AddWithValue("key", write.Intent.Key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;
        long? expected = reader.IsDBNull(5) ? null : reader.GetInt64(5);
        if (reader.GetString(0) != write.EntityKind || reader.GetString(1) != write.Intent.Identity
            || reader.GetString(4) != write.Intent.PayloadDigest || expected != write.Intent.ExpectedVersion
            || reader.GetString(6) != write.Intent.Operation)
            return new TypedApplyResult(null, "key_payload_mismatch");
        if (!reader.GetBoolean(7))
            return new TypedApplyResult(null, "idempotency_key_expired");
        return new TypedApplyResult(Receipt(ns, write, reader.GetInt64(2), reader.GetInt64(3)), null, Replay: true);
    }

    internal static string UnsupportedWrite(string kind) => kind == TypedTargetWire.Enrollment
        ? "atomic_parent_preconditions_unsupported"
        : "typed_writes_unsupported";

    private static TypedTargetReceipt Receipt(TargetNamespace ns, TypedTargetWrite write, long targetId, long version) =>
        new(ns.Id, write.EntityKind, write.Intent.Identity, Id(targetId), version, write.Intent.PayloadDigest,
            write.Intent.ExpectedVersion, write.Intent.Operation, write.Intent.Key);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static void AddScope(NpgsqlCommand command, TargetNamespace ns, string kind, string identity)
    {
        command.Parameters.AddWithValue("ns", ns.Id);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("identity", identity);
    }

    private static void AddIntent(NpgsqlCommand command, TargetNamespace ns, TypedTargetWrite write)
    {
        AddScope(command, ns, write.EntityKind, write.Intent.Identity);
        command.Parameters.AddWithValue("digest", write.Intent.PayloadDigest);
        command.Parameters.AddWithValue("expected", NpgsqlDbType.Bigint, (object?)write.Intent.ExpectedVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("operation", write.Intent.Operation);
        command.Parameters.AddWithValue("key", write.Intent.Key);
    }

    private sealed record Current(long TargetId, long Version);
}
