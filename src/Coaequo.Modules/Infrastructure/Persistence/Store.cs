using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Coaequo.Modules.Infrastructure.Persistence;

public sealed class Store : IAsyncDisposable
{
    private readonly Lazy<NpgsqlDataSource> app;
    private readonly Lazy<NpgsqlDataSource> identity;
    private readonly Lazy<NpgsqlDataSource> platform;
    private readonly Lazy<NpgsqlDataSource> discovery;

    public const string RequiredMigration = "20261230000100_AccessAuditPlatform";

    public Store(IConfiguration config)
    {
        app = Source(config, "App", 12);
        identity = Source(config, "Identity", 4);
        platform = Source(config, "Platform", 2);
        discovery = Source(config, "Discovery", 2);
    }

    internal NpgsqlDataSource Identity => identity.Value;
    internal NpgsqlDataSource Platform => platform.Value;
    internal NpgsqlDataSource Discovery => discovery.Value;

    private static Lazy<NpgsqlDataSource> Source(IConfiguration config, string name, int max)
    {
        return new(() =>
        {
            var supplied = config.GetConnectionString(name)
                ?? throw new InvalidOperationException("Missing configured database role: " + name);
            var cs = new NpgsqlConnectionStringBuilder(supplied)
            {
                MaxPoolSize = config.GetValue("Coaequo:Pool:" + name, max),
                MinPoolSize = 0,
                CommandTimeout = 15,
                IncludeErrorDetail = false,
                ApplicationName = "coaequo-" + name.ToLowerInvariant()
            };
            if (cs.MaxPoolSize is < 1 or > 64 || cs.NoResetOnClose || cs.Multiplexing)
            {
                throw new InvalidOperationException("Unsafe Postgres pool settings.");
            }

            return NpgsqlDataSource.Create(cs.ConnectionString);
        });
    }

    public async Task<ScopedTransaction> OpenAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A verified tenant scope is required.", nameof(tenantId));
        }

        var connection = await app.Value.OpenConnectionAsync(ct);
        NpgsqlTransaction? tx = null;
        try
        {
            tx = await connection.BeginTransactionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                "SELECT set_config('coaequo.tenant_id', @tenant, true)", connection, tx);
            cmd.Parameters.AddWithValue("tenant", tenantId.ToString("D"));
            await cmd.ExecuteNonQueryAsync(ct);
            return new ScopedTransaction(connection, tx, tenantId);
        }
        catch
        {
            if (tx is not null)
            {
                await tx.DisposeAsync();
            }

            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<bool> ReadyAsync(CancellationToken ct,bool checkIdentity=false,bool checkDiscovery=false)
    {
        try
        {
            await using var connection = await app.Value.OpenConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM public.\"__EFMigrationsHistory\" WHERE \"MigrationId\" = @migration)",
                connection) { CommandTimeout = 2 };
            cmd.Parameters.AddWithValue("migration", Coaequo.Modules.Execution.Infrastructure.BundleLogicalContractPinMigration.Id);
            if (await cmd.ExecuteScalarAsync(ct) is not true) return false;
            if (checkIdentity) await ProbeAsync(Identity,"SELECT 1 FROM access.session WHERE FALSE",ct);
            if (checkDiscovery) await ProbeAsync(Discovery,"SELECT 1 FROM execution.work_discovery WHERE FALSE",ct);
            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task ProbeAsync(NpgsqlDataSource source,string sql,CancellationToken ct)
    {
        await using var connection=await source.OpenConnectionAsync(ct);
        await using var command=new NpgsqlCommand(sql,connection){CommandTimeout=2};
        await command.ExecuteNonQueryAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var field in new[] { app, identity, platform, discovery })
        {
            if (field.IsValueCreated)
            {
                await field.Value.DisposeAsync();
            }
        }
    }
}

public sealed class ScopedTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId)
    : IAsyncDisposable
{
    public NpgsqlConnection Connection { get; } = connection;
    public NpgsqlTransaction Transaction { get; } = transaction;
    public Guid TenantId { get; } = tenantId;

    public Task CommitAsync(CancellationToken ct) => Transaction.CommitAsync(ct);
    public NpgsqlCommand Command(string sql) => new(sql, Connection, Transaction);


    public async ValueTask DisposeAsync()
    {
        try
        {
            await Transaction.DisposeAsync();
        }
        finally
        {
            await Connection.DisposeAsync();
        }
    }
}
