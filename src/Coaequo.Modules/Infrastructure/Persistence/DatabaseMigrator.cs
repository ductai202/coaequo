using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;

namespace Coaequo.Modules.Infrastructure.Persistence;

public sealed class CoaequoDbContext(DbContextOptions<CoaequoDbContext> options) : DbContext(options);

public static class DatabaseMigrator
{
    public static async Task RunAsync(IConfiguration config, CancellationToken ct = default)
    {
        var connectionString = config.GetConnectionString("Migrator")
            ?? throw new InvalidOperationException("Migrator credentials are only available to the migration job.");
        await using var db = new CoaequoDbContext(
            new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(connectionString).Options);
        await db.Database.MigrateAsync(ct);
    }
}

[DbContext(typeof(CoaequoDbContext))]
[Migration(Store.RequiredMigration)]
public sealed class AccessAuditPlatformMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        MigrationScripts.Apply(migrationBuilder, "001_access.sql");
        migrationBuilder.Sql("GRANT SELECT ON public.\"__EFMigrationsHistory\" TO coaequo_app;");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Apply a separately reviewed forward migration or restore procedure.");
}

internal static class MigrationScripts
{
    public static void Apply(MigrationBuilder builder, string filename)
    {
        var assembly = typeof(MigrationScripts).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name =>
            name.EndsWith("." + filename, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Embedded migration is missing: " + filename);
        using var reader = new StreamReader(stream);
        builder.Sql(reader.ReadToEnd());
    }
}
