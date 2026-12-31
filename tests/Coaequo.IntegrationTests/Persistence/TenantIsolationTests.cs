using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Access.Infrastructure;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Dapper;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Persistence;

public sealed class TenantIsolationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();
    private readonly Guid a = Guid.NewGuid(), b = Guid.NewGuid();
    private Store store = null!;
    private string appCs = null!, discoveryCs = null!;
    private readonly Guid actor=Guid.NewGuid();

    public async ValueTask InitializeAsync()
    {
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        var owner = postgres.GetConnectionString();
        await DatabaseMigrator.RunAsync(CreateConfig(owner,owner), TestContext.Current.CancellationToken);
        await using var sql = new NpgsqlConnection(owner);
        await sql.OpenAsync(TestContext.Current.CancellationToken);
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        await sql.ExecuteAsync($"""
            ALTER ROLE coaequo_app LOGIN PASSWORD '{password}';
            ALTER ROLE coaequo_discovery LOGIN PASSWORD '{password}';
            ALTER ROLE coaequo_identity LOGIN PASSWORD '{password}';
            """);
        await sql.ExecuteAsync("INSERT INTO access.tenant(id,name) VALUES (@a,'Tenant A'),(@b,'Tenant B')",new { a,b });
        appCs = new NpgsqlConnectionStringBuilder(owner)
            { Username="coaequo_app",Password=password,MaxPoolSize=1 }.ConnectionString;
        discoveryCs = new NpgsqlConnectionStringBuilder(owner)
            { Username="coaequo_discovery",Password=password,MaxPoolSize=1 }.ConnectionString;
        await sql.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name) VALUES(@actor,'https://fixture.invalid/dex','synthetic-subject','Synthetic Engineer');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles) VALUES(@a,@actor,'Synthetic Engineer',ARRAY['Engineer','Approver']);
            """,new { actor,a });
        var identityCs=new NpgsqlConnectionStringBuilder(owner)
            {Username="coaequo_identity",Password=password,MaxPoolSize=1}.ConnectionString;
        store = new Store(CreateConfig(owner,appCs,identityCs));
    }

    [Fact]
    public async Task Scope_is_transactional_on_reused_connection_and_append_only_updates_are_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = Guid.NewGuid();
        int backend;
        await using (var tx = await store.OpenAsync(a,ct))
        {
            Assert.Equal(a,await tx.Connection.QuerySingleAsync<Guid>("SELECT id FROM access.tenant",transaction:tx.Transaction));
            backend = await tx.Connection.QuerySingleAsync<int>("SELECT pg_backend_pid()",transaction:tx.Transaction);
            await tx.Connection.ExecuteAsync("""
                INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id) VALUES (@a,@scope,@scope,'fixture',@scope)
                """,new { a,scope },tx.Transaction);
            await tx.CommitAsync(ct);
        }
        await using (var tx = await store.OpenAsync(b,ct))
        {
            Assert.Equal(backend,await tx.Connection.QuerySingleAsync<int>("SELECT pg_backend_pid()",transaction:tx.Transaction));
            Assert.Equal(b,await tx.Connection.QuerySingleAsync<Guid>("SELECT id FROM access.tenant",transaction:tx.Transaction));
            Assert.Equal(0,await tx.Connection.QuerySingleAsync<int>("SELECT count(*)::int FROM audit.audit_event",transaction:tx.Transaction));
            var ex = await Assert.ThrowsAsync<PostgresException>(() => tx.Connection.ExecuteAsync(
                "UPDATE audit.audit_event SET action='not_allowed'",transaction:tx.Transaction));
            Assert.Equal("42501",ex.SqlState);
        }
        await using var fresh = new NpgsqlConnection(appCs);
        Assert.Equal(0,await fresh.QuerySingleAsync<int>("SELECT count(*)::int FROM audit.audit_event"));
        await using var discovery = new NpgsqlConnection(discoveryCs);
        Assert.Equal(0,await discovery.QuerySingleAsync<int>("SELECT count(*)::int FROM execution.work_discovery"));
        var denied = await Assert.ThrowsAsync<PostgresException>(() => discovery.QuerySingleAsync<int>("SELECT count(*)::int FROM audit.audit_event"));
        Assert.Equal("42501",denied.SqlState);
    }

    [Fact]
    public async Task Server_ticket_materializes_current_scoped_roles_and_revoke_is_immediate()
    {
        var ct=TestContext.Current.CancellationToken;
        var auth=new DatabaseTicketStore(store);
        var principal=new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("iss","https://fixture.invalid/dex"),new Claim("sub","synthetic-subject")],"fixture"));
        var key=await auth.StoreAsync(new AuthenticationTicket(principal,DatabaseTicketStore.Scheme));
        var signedIn=Assert.IsType<AuthenticationTicket>(await auth.RetrieveAsync(key));
        Assert.Equal(actor.ToString("D"),signedIn.Principal.FindFirstValue("actor_id"));
        Assert.Equal(a.ToString("D"),signedIn.Principal.FindFirstValue("tenant_id"));
        Assert.True(signedIn.Principal.IsInRole("Approver"));
        Assert.Null(signedIn.Principal.FindFirstValue("auth_time"));
        await using (var tx=await store.OpenAsync(a,ct))
        {
            await tx.Connection.ExecuteAsync("UPDATE access.membership SET roles=ARRAY['Engineer'] WHERE actor_id=@actor",
                new {actor},tx.Transaction);
            await tx.CommitAsync(ct);
        }
        Assert.False((await auth.RetrieveAsync(key))!.Principal.IsInRole("Approver"));
        await auth.RemoveAsync(key);
        Assert.Null(await auth.RetrieveAsync(key));
    }

    public async ValueTask DisposeAsync()
    {
        if (store is not null) await store.DisposeAsync();
        await postgres.DisposeAsync();
    }

    private static IConfiguration CreateConfig(string owner,string app,string? identity=null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ConnectionStrings:Migrator"]=owner,["ConnectionStrings:App"]=app,["ConnectionStrings:Identity"]=identity,["Coaequo:Pool:App"]="1"
        }).Build();
}
