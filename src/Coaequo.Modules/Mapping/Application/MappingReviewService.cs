
using System.Security.Cryptography;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Dapper;
using static Coaequo.Modules.Sources.Application.SourcesService;

namespace Coaequo.Modules.Mapping.Application;

public sealed class MappingReviewService(Store store, ISnapshotReader snapshots, IMappingSuggestionService suggestions)
    : IPublishedMappingReader
{
    private sealed record Definition(Guid Id, string Name, Guid SnapshotId, string Status,
        long Revision, int PolicyVersion);
    private sealed record DecisionRow(string TargetField, string Decision, string Reason, string? Pipeline);
    private sealed record VersionRow(Guid Id, long Version, Guid SnapshotId, string SnapshotHash,
        int SchemaVersion, int PolicyVersion, string Hash, string Fields);
    private const string DefinitionColumns = "id,name,snapshot_id AS SnapshotId,state AS Status,revision,policy_version AS PolicyVersion";
    private const string VersionColumns = """
        mapping_id AS Id,version,snapshot_id AS SnapshotId,snapshot_hash AS SnapshotHash,
        schema_version AS SchemaVersion,policy_version AS PolicyVersion,content_hash AS Hash,fields::text
        """;
    private static readonly JsonSerializerOptions Json = ImportJobHandler.Json;

    public async Task<IReadOnlyList<MappingListItem>> ListAsync(Guid tenantId, Guid? after, int limit, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return (await tx.Connection.QueryAsync<MappingListItem>(Cmd(tx, """
            SELECT id,name,snapshot_id AS SnapshotId,revision,
                CASE WHEN state='Published' THEN revision END AS PublishedVersion,state AS Status
            FROM mapping.mapping_definition WHERE tenant_id=@tenantId AND mapping_shape=1 AND (CAST(@after AS uuid) IS NULL OR id>@after)
            ORDER BY id LIMIT @limit
            """, new { tenantId, after, limit = Math.Clamp(limit, 1, 100) }, ct))).AsList();
    }

    public async Task<MappingView> GetAsync(Guid tenantId, Guid id, bool canMutate, long? requestedVersion, CancellationToken ct)
    {
        Definition def;
        IReadOnlyList<DecisionRow> decisions;
        VersionRow? published;
        await using (var tx = await store.OpenAsync(tenantId, ct))
        {
            def = await GetDefinitionAsync(tx, id, false, ct) ?? throw Problem("mapping_not_found", 404);
            if (requestedVersion is not null && requestedVersion != def.Revision)
                throw Problem("mapping_revision_conflict", 409);
            decisions = await DecisionsAsync(tx, id, def.Revision, ct);
            published = def.Status == "Published" ? await FindVersionInScopeAsync(tx, id, def.Revision, ct) : null;
        }
        var snapshot = await RequireSnapshotAsync(tenantId, def.SnapshotId, ct);
        return BuildView(def, snapshot, decisions, canMutate, published);
    }

    public async Task<MappingView> CreateAsync(CurrentScope scope, CreateMapping input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        var tenantId = scope.TenantId!.Value;
        var name = CleanLabel(input.Name);
        var snapshot = await RequireSnapshotAsync(tenantId, input.SnapshotId, ct);
        if (snapshot.AcceptedRows == 0)
            throw Problem("snapshot_has_no_records", 409);
        var id = Guid.CreateVersion7();
        var policy = RuleMappingSuggestionService.PolicyVersion;
        await using var tx = await store.OpenAsync(tenantId, ct);
        await RequireActiveAsync(tx, ct);
        var def = await tx.Connection.QuerySingleAsync<Definition>(Cmd(tx, $"""
            INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,policy_version,created_by)
            VALUES(@tenantId,@id,@name,@snapshotId,'Draft',@policy,@actor)
            RETURNING {DefinitionColumns}
            """, new { tenantId, id, name, snapshotId = snapshot.Id, policy, actor = scope.ActorId }, ct));
        await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "mapping.created", id, null, ct);
        await tx.CommitAsync(ct);
        return BuildView(def, snapshot, [], true, null);
    }

    public async Task<MappingView> DecideAsync(CurrentScope scope, Guid id, MappingDecision input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        var tenantId = scope.TenantId!.Value;
        ValidateReason(input.Reason);
        if (input.Decision is not ("Accept" or "Change" or "Reject" or "Defer"))
            throw Problem("mapping_decision_invalid", 400);
        var field = RuleMappingSuggestionService.LearnerFields.SingleOrDefault(x => x.Name == input.TargetField)
            ?? throw Problem("mapping_target_field_invalid", 400);

        // Snapshot data is immutable; read outside the short lock on the mapping lifecycle row.
        var def = await FindDraftAsync(tenantId, id, input.ExpectedVersion, ct);
        var snapshot = await RequireSnapshotAsync(tenantId, def.SnapshotId, ct);
        var candidate = suggestions.Suggest(snapshot.Fields, field.Name);
        IReadOnlyList<PipelineStep>? pipeline = input.Decision switch
        {
            "Accept" when input.Pipeline is null && candidate.Kind != "Unresolved" => candidate.Pipeline,
            "Change" when input.Pipeline is not null => input.Pipeline,
            "Defer" or "Reject" when input.Pipeline is null => null,
            _ => throw Problem("mapping_decision_pipeline_invalid", 400)
        };
        if (pipeline is not null)
            ValidateLearnerField(field, pipeline, snapshot.Fields);

        await using (var tx = await store.OpenAsync(tenantId, ct))
        {
            await RequireActiveAsync(tx, ct);
            def = await RequireDraftInScopeAsync(tx, id, input.ExpectedVersion, lockRow: true, ct);
            var revision = def.Revision + 1;
            await tx.Connection.ExecuteAsync(Cmd(tx, """
                INSERT INTO mapping.mapping_decision(tenant_id,mapping_id,revision,target_field,decision,reason,pipeline,actor_id)
                VALUES(@tenantId,@id,@revision,@targetField,@decision,@reason,CAST(@pipeline AS jsonb),@actor);
                UPDATE mapping.mapping_definition SET revision=@revision
                WHERE tenant_id=@tenantId AND id=@id AND state='Draft' AND revision=@expected;
                """, new { tenantId, id, revision, targetField = field.Name, input.Decision, reason = input.Reason.Trim(),
                pipeline = pipeline is null ? null : JsonSerializer.Serialize(pipeline, Json),
                actor = scope.ActorId, expected = input.ExpectedVersion }, ct));
            await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "mapping.field.decided", id, input.Decision, ct);
            var decisions = await DecisionsAsync(tx, id, revision, ct);
            await tx.CommitAsync(ct);
            return BuildView(def with { Revision = revision }, snapshot, decisions, true, null);
        }
    }

    public async Task<MappingView> PublishAsync(CurrentScope scope, Guid id, PublishMapping input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        var tenantId = scope.TenantId!.Value;
        ValidateReason(input.Reason);
        var def = await FindDraftAsync(tenantId, id, input.ExpectedVersion, ct);
        var snapshot = await RequireSnapshotAsync(tenantId, def.SnapshotId, ct);
        await using var tx = await store.OpenAsync(tenantId, ct);
        await RequireActiveAsync(tx, ct);
        def = await RequireDraftInScopeAsync(tx, id, input.ExpectedVersion, lockRow: true, ct);
        var decisions = await DecisionsAsync(tx, id, def.Revision, ct);
        var fields = new List<FieldMapping>();
        var omissions = new List<string>();
        foreach (var target in RuleMappingSuggestionService.LearnerFields)
        {
            var decision = decisions.SingleOrDefault(d => d.TargetField == target.Name);
            if (decision is null)
                throw Problem(target.Required ? "required_mapping_unresolved" : "explicit_omission_required", 409);
            if (decision.Pipeline is null)
            {
                if (target.Required)
                    throw Problem("required_mapping_unresolved", 409);
                omissions.Add(target.Name + ":" + decision.Decision);
                continue;
            }
            var pipeline = JsonSerializer.Deserialize<PipelineStep[]>(decision.Pipeline, Json)
                ?? throw Problem("mapping_pipeline_invalid", 409);
            ValidateLearnerField(target, pipeline, snapshot.Fields);
            // Stable table order and field order make the immutable digest independent of request dictionary ordering.
            var canonical = pipeline.Select(p => p.Table is null ? p : p with
            {
                Table = p.Table.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
            }).ToArray();
            fields.Add(new(target.Name, target.DataType, target.Required, canonical));
        }

        var version = def.Revision + 1;
        var persistentFields = JsonSerializer.Serialize(fields, Json);
        var canonicalBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            contract = "learner-mapping-v1",
            snapshot.Id, snapshot.Sha256, snapshot.SchemaVersion, def.PolicyVersion, version, fields, omissions
        }, Json);
        var hash = Convert.ToHexStringLower(SHA256.HashData(canonicalBytes));
        var stamp = await tx.Connection.QuerySingleAsync<VersionRow>(Cmd(tx, $"""
            INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,
                schema_version,policy_version,fields,actor_id,reason)
            VALUES(@tenantId,@id,@version,@hash,@snapshotId,@snapshotHash,@schemaVersion,@policyVersion,
                CAST(@persistentFields AS jsonb),@actor,@reason)
            RETURNING {VersionColumns}
            """, new { tenantId, id, version, hash, snapshotId = snapshot.Id, snapshotHash = snapshot.Sha256,
                snapshot.SchemaVersion, def.PolicyVersion, persistentFields, actor = scope.ActorId, reason = input.Reason.Trim() }, ct));
        await tx.Connection.ExecuteAsync(Cmd(tx, """
            UPDATE mapping.mapping_definition SET state='Published',revision=@version
            WHERE tenant_id=@tenantId AND id=@id AND state='Draft' AND revision=@expected
            """, new { tenantId, id, version, expected = input.ExpectedVersion }, ct));
        await AuditWriter.AppendAsync(tx, tenantId, scope.ActorId, "mapping.published", id, "immutable_mapping_version", ct);
        await tx.CommitAsync(ct);
        return BuildView(def with { Status = "Published", Revision = version }, snapshot, decisions, false, stamp);
    }

    public async Task<MappingFieldPreview> PreviewAsync(Guid tenantId, Guid id, string field, long revision, CancellationToken ct)
    {
        var view = await GetAsync(tenantId, id, false, revision, ct);
        var picked = view.Fields.SingleOrDefault(f => f.TargetField == field) ?? throw Problem("mapping_target_field_invalid", 404);
        var pipeline = picked.Decision is null ? picked.Suggestion.Pipeline : picked.Pipeline;
        if (pipeline is null || pipeline.Count == 0)
            return new(field, 0, 0, 0, []);
        var rows = await snapshots.ReadPageAsync(new(tenantId, view.SnapshotId), 25, ct);
        var mapping = new FieldMapping(field, picked.DataType, picked.Required, pipeline);
        var outcomes = rows.Select(row => TransformExecutor.Transform(mapping, row)).ToArray();
        var held = outcomes.Where(x => !x.Succeeded).GroupBy(x => x.Problem!, StringComparer.Ordinal)
            .Select(g => new RejectionCount(g.Key, g.LongCount())).OrderBy(x => x.Code, StringComparer.Ordinal).ToArray();
        return new(field, outcomes.Length, outcomes.Count(x => x.Succeeded), outcomes.Count(x => !x.Succeeded), held);
    }

    public async Task<bool> IsCurrentPublishedAsync(Guid tenantId, Guid mappingId, long version, string hash, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return await IsCurrentPublishedAsync(tx, mappingId, version, hash, ct);
    }

    public static Task<bool> IsCurrentPublishedAsync(ScopedTransaction tx, Guid mappingId, long version, string hash, CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<bool>(Cmd(tx, """
            SELECT EXISTS(SELECT 1 FROM mapping.mapping_version v
                JOIN mapping.mapping_definition d ON d.tenant_id=v.tenant_id AND d.id=v.mapping_id
                WHERE v.tenant_id=@tenantId AND v.mapping_id=@mappingId AND v.version=@version AND v.content_hash=@hash
                    AND d.mapping_shape=1 AND v.mapping_shape=1 AND d.state='Published' AND d.revision=v.version AND v.policy_version=@policy)
            """, new { tenantId = tx.TenantId, mappingId, version, hash, policy = RuleMappingSuggestionService.PolicyVersion }, ct));

    public async Task<MappingVersion?> FindPublishedAsync(Guid tenantId, Guid mappingId, long version, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        var row = await FindVersionInScopeAsync(tx, mappingId, version, ct);
        return row is null ? null : new(row.Id, row.Version, row.SnapshotId, row.SnapshotHash, row.SchemaVersion,
            row.PolicyVersion, row.Hash, JsonSerializer.Deserialize<FieldMapping[]>(row.Fields, Json)
            ?? throw new InvalidDataException("Published mapping contract is invalid."));
    }

    private async Task<Definition> FindDraftAsync(Guid tenantId, Guid id, long expected, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return await RequireDraftInScopeAsync(tx, id, expected, lockRow: false, ct);
    }

    private static async Task<Definition> RequireDraftInScopeAsync(ScopedTransaction tx, Guid id, long expected, bool lockRow, CancellationToken ct)
    {
        var def = await GetDefinitionAsync(tx, id, lockRow, ct) ?? throw Problem("mapping_not_found", 404);
        if (def.Status != "Draft" || def.Revision != expected || def.PolicyVersion != RuleMappingSuggestionService.PolicyVersion)
            throw Problem("mapping_revision_conflict", 409);
        return def;
    }

    private static Task<Definition?> GetDefinitionAsync(ScopedTransaction tx, Guid id, bool lockRow, CancellationToken ct) =>
        tx.Connection.QuerySingleOrDefaultAsync<Definition>(Cmd(tx, $"""
            SELECT {DefinitionColumns} FROM mapping.mapping_definition WHERE tenant_id=@tenantId AND id=@id AND mapping_shape=1
            {(lockRow ? "FOR UPDATE" : "")}
            """, new { tenantId = tx.TenantId, id }, ct));

    private static Task<VersionRow?> FindVersionInScopeAsync(ScopedTransaction tx, Guid id, long version, CancellationToken ct) =>
        tx.Connection.QuerySingleOrDefaultAsync<VersionRow>(Cmd(tx, $"""
            SELECT {VersionColumns} FROM mapping.mapping_version v
            WHERE v.tenant_id=@tenantId AND v.mapping_id=@id AND v.version=@version AND v.mapping_shape=1 AND EXISTS(
                SELECT 1 FROM mapping.mapping_definition d WHERE d.tenant_id=v.tenant_id AND d.id=v.mapping_id
                    AND d.mapping_shape=1 AND d.state='Published' AND d.revision=v.version
            )
            """, new { tenantId = tx.TenantId, id, version }, ct));

    private static async Task<IReadOnlyList<DecisionRow>> DecisionsAsync(ScopedTransaction tx, Guid id, long revision, CancellationToken ct) =>
        (await tx.Connection.QueryAsync<DecisionRow>(Cmd(tx, """
            SELECT DISTINCT ON(target_field) target_field AS TargetField,decision,reason,pipeline::text
            FROM mapping.mapping_decision WHERE tenant_id=@tenantId AND mapping_id=@id AND mapping_shape=1 AND revision<=@revision
            ORDER BY target_field,revision DESC
            """, new { tenantId = tx.TenantId, id, revision }, ct))).AsList();

    private async Task<SealedSnapshot> RequireSnapshotAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        var snapshot = await snapshots.FindSealedAsync(tenantId, id, ct) ?? throw Problem("sealed_snapshot_required", 404);
        if (snapshot.IsTyped)
            throw Problem("typed_snapshot_requires_v2", 409);
        return snapshot;
    }

    private MappingView BuildView(Definition def, SealedSnapshot snapshot, IReadOnlyList<DecisionRow> decisions,
        bool canMutate, VersionRow? version)
    {
        var fields = RuleMappingSuggestionService.LearnerFields.Select(
            target =>
            {
                var decision = decisions.SingleOrDefault(d => d.TargetField == target.Name);
                var candidate = suggestions.Suggest(snapshot.Fields, target.Name);
                var pipeline = decision?.Pipeline is null ? null : JsonSerializer.Deserialize<PipelineStep[]>(decision.Pipeline, Json);
                return new FieldMappingView(target.Name, target.DataType, target.Required, candidate,
                    decision?.Decision, pipeline, decision?.Reason, pipeline is not null ? "Checked" :
                        target.Required ? "Required" : decision is not null ? "Omitted" : "Review");
            }).ToArray();
        string[] actions = !canMutate || def.Status != "Draft" ? [] :
            fields.All(f => f.Pipeline is not null || !f.Required && f.Decision is not null)
                ? ["decisions","publish"] : ["decisions"];
        return new(def.Id, def.Name, def.SnapshotId, snapshot.Sha256, def.Revision, version?.Version,
            def.Status, version?.Hash, def.PolicyVersion, snapshot.Fields, fields, actions);
    }

    private static void ValidateLearnerField(LearnerField target, IReadOnlyList<PipelineStep> pipeline, IReadOnlyList<SourceField> schema)
    {
        var issue = TransformationValidator.Validate(new(target.Name,target.DataType,target.Required,pipeline), schema);
        if (issue is not null)
            throw Problem(issue, 400);

        // The general DSL does not imply permission to invent fields on the source-authoritative learner adapter.
        if (pipeline[0].Op != "copy")
            throw Problem("authoritative_source_required", 400);
        var allowed = target.Name switch
        {
            "employeeNumber" or "legalName" => pipeline.All(p => p.Op is "copy" or "trim"),
            "hireDate" => pipeline.All(p => p.Op is "copy" or "trim" or "parseDate"),
            "sourceVersion" => pipeline.All(p => p.Op is "copy" or "trim" or "parseNumber"),
            "status" => pipeline.All(p => p.Op is "copy" or "trim" or "mapValue") && pipeline.Last() is { Op: "mapValue", Table: { } table }
                && table.Keys.All(k => k is "1" or "2" or "3" or "Active" or "Inactive" or "On leave")
                && table.All(kv => kv.Key switch
                {
                    "1" or "Active" => kv.Value == "Active",
                    "2" or "Inactive" => kv.Value == "Inactive",
                    "3" or "On leave" => kv.Value == "On leave",
                    _ => false
                }),
            _ => false
        };
        if (!allowed)
            throw Problem("learner_policy_required", 400);
    }

    private static SourceProblemException Problem(string code, int status) => new(code, status);
}
