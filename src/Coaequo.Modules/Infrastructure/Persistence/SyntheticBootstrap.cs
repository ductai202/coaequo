using System.Text;
using Dapper;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Coaequo.Modules.Infrastructure.Persistence;

public static class SyntheticBootstrap
{
    private static readonly Guid TenantA=Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid TenantB=Guid.Parse("10000000-0000-4000-8000-000000000002");

    public static async Task RunAsync(IConfiguration config,bool isDevelopment,CancellationToken ct=default)
    {
        if (!isDevelopment) throw new InvalidOperationException("Synthetic provisioning is disabled outside Development.");
        var issuer=config["Coaequo:Oidc:Authority"] ?? throw new InvalidOperationException("Dex fixture issuer required.");
        var cs=config.GetConnectionString("Migrator") ?? throw new InvalidOperationException("Migration credentials required.");
        await using var sql=new NpgsqlConnection(cs);
        await sql.OpenAsync(ct);
        await using var tx=await sql.BeginTransactionAsync(ct);
        foreach (var name in new[]{ "App","Identity","Platform","Discovery","Cap" })
        {
            var password=config["Coaequo:Bootstrap:"+name+"Password"];
            if (string.IsNullOrWhiteSpace(password) || password.Length<20)
                throw new InvalidOperationException("Generate unique local database passwords first.");
            var alter=await sql.QuerySingleAsync<string>(new CommandDefinition(
                "SELECT format('ALTER ROLE %I LOGIN PASSWORD %L',@role,@password)",
                new {role="coaequo_"+name.ToLowerInvariant(),password},tx,cancellationToken:ct));
            await sql.ExecuteAsync(new CommandDefinition(alter,transaction:tx,cancellationToken:ct));
        }
        await sql.ExecuteAsync(new CommandDefinition("""
            INSERT INTO access.tenant(id,name) VALUES (@a,'Learning Lab A'),(@b,'Learning Lab B') ON CONFLICT DO NOTHING
            """,new {a=TenantA,b=TenantB},tx,cancellationToken:ct));
        var fixtures=new[]
        {
            new Fixture("coaequo-engineer","Demo Engineer",TenantA,["Engineer"]),
            new Fixture("coaequo-approver","Demo Approver",TenantA,["Approver"]),
            new Fixture("coaequo-operator","Demo Operator",TenantA,["Operator"]),
            new Fixture("coaequo-auditor","Demo Auditor",TenantA,["Auditor"]),
            new Fixture("coaequo-tenant-admin","Demo Tenant Admin",TenantA,["TenantAdmin"]),
            new Fixture("coaequo-platform","Demo Platform Admin",null,[]),
            new Fixture("coaequo-tenant-b","Demo Tenant B Engineer",TenantB,["Engineer"])
        };
        foreach (var fixture in fixtures)
        {
            var proposed=Guid.CreateVersion7();
            var actor=await sql.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO access.account(id,issuer,subject,display_name) VALUES (@proposed,@issuer,@sub,@Name)
                ON CONFLICT (issuer,subject) DO UPDATE SET display_name=EXCLUDED.display_name RETURNING id
                """,new {proposed,issuer,sub=DexLocalSubject(fixture.UserId),fixture.Name},tx,cancellationToken:ct));
            if (fixture.Tenant is { } tenant)
            {
                await sql.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
                    VALUES (@tenant,@actor,@Name,@Roles) ON CONFLICT DO NOTHING
                    """,new {tenant,actor,fixture.Name,fixture.Roles},tx,cancellationToken:ct));
            }
            else
            {
                await sql.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO platform.platform_grant(actor_id) VALUES (@actor) ON CONFLICT DO NOTHING
                    """,new {actor},tx,cancellationToken:ct));
            }
        }
        await tx.CommitAsync(ct);
    }

    // Fixture only: Dex 2.46 local connector IDTokenSubject wire format. Production uses opaque verified issuer/sub.
    internal static string DexLocalSubject(string userId)
    {
        var identity=Encoding.UTF8.GetBytes(userId);
        if (identity.Length is <1 or >100) throw new ArgumentOutOfRangeException(nameof(userId));
        byte[] protobuf=[10,(byte)identity.Length,..identity,18,5,.. "local"u8];
        return WebEncoders.Base64UrlEncode(protobuf);
    }

    private sealed record Fixture(string UserId,string Name,Guid? Tenant,string[] Roles);
}
