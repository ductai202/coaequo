using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Execution;

public sealed class BundleExecutionEvidenceMigrationTests
{
    private const string EvidenceMigration="20261231001600_BundleExecutionEvidence";
    private const string PriorMigration="20261231001520_ConflictMergeCandidate";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_or_prior_schema_has_inert_typed_evidence_and_original_guards(bool upgrade)
    {
        var ct=TestContext.Current.CancellationToken;
        await using var postgres=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await postgres.StartAsync(ct);
        var cs=postgres.GetConnectionString();
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        Assert.Contains(EvidenceMigration,db.Database.GetMigrations());
        Assert.Contains("20261231001610_BundleLogicalContractPin",db.Database.GetMigrations());
        await using var owner=new NpgsqlConnection(cs);
        await owner.OpenAsync(ct);
        await using var readiness=new Store(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?> {["ConnectionStrings:App"]=cs}).Build());
        if(upgrade)
        {
            await db.GetService<IMigrator>().MigrateAsync(PriorMigration,ct);
            Assert.False(await readiness.ReadyAsync(ct));
            Assert.Null(await owner.ExecuteScalarAsync<string?>("SELECT to_regclass('execution.bundle_wire_intent')::text"));
        }
        if(upgrade)
        {
            await db.GetService<IMigrator>().MigrateAsync(EvidenceMigration,ct);
            Assert.False(await readiness.ReadyAsync(ct));
            Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM information_schema.columns WHERE table_schema='execution' AND table_name='migration_plan' AND column_name='bundle_logical_contract'"));
        }
        await db.Database.MigrateAsync(ct);
        Assert.True(await readiness.ReadyAsync(ct));
        Assert.Contains("20261231001610_BundleLogicalContractPin",await db.Database.GetAppliedMigrationsAsync(ct));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM pg_constraint WHERE conname='bundle_logical_contract_016a' AND conrelid='execution.migration_plan'::regclass AND convalidated"));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM pg_trigger WHERE tgname='guard_bundle_logical_contract_016a' AND tgrelid='execution.migration_plan'::regclass AND tgenabled='O'"));
        Assert.Contains(EvidenceMigration,await db.Database.GetAppliedMigrationsAsync(ct));
        await db.Database.MigrateAsync(ct);
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.bundle_wire_intent"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.bundle_wire_parent_reference"));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='execution' AND c.relname IN ('bundle_wire_intent','bundle_wire_parent_reference')
              AND c.relrowsecurity AND c.relforcerowsecurity
            """));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_policy WHERE polrelid IN
              ('execution.bundle_wire_intent'::regclass,'execution.bundle_wire_parent_reference'::regclass)
            """));
        Assert.Equal(6,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_constraint WHERE contype='f' AND convalidated AND conrelid IN
              ('execution.bundle_wire_intent'::regclass,'execution.bundle_wire_parent_reference'::regclass)
            """));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_trigger WHERE NOT tgisinternal AND tgenabled='O' AND tgname IN
              ('guard_bundle_wire_intent_immutable','guard_bundle_wire_parent_immutable')
            """));
        foreach(var table in new[]{"execution.bundle_wire_intent","execution.bundle_wire_parent_reference"})
        foreach(var role in new[]{"coaequo_app","coaequo_identity","coaequo_platform","coaequo_discovery","coaequo_cap"})
        foreach(var privilege in new[]{"SELECT","INSERT","UPDATE","DELETE","TRUNCATE"})
            Assert.False(await owner.ExecuteScalarAsync<bool>(
                "SELECT has_table_privilege(@role,@table,@privilege)",new{role,table,privilege}));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_constraint WHERE conname IN ('bundle_approval_shape_015','item_state_by_shape')
              AND convalidated AND conrelid IN ('execution.migration_plan'::regclass,'execution.migration_item'::regclass)
            """));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_trigger WHERE tgrelid='execution.target_effect'::regclass
            AND tgname='guard_v2_effect_011' AND tgenabled='O'
            """));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link"));
    }
}
