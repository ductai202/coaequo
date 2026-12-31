using DotNetCore.CAP;
using DotNetCore.CAP.PostgreSql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Coaequo.Modules.Infrastructure.Persistence;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class CapSchemaMigration : Migration
{
    public const string Id="20261230000800_CapSchema";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"008_cap.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Retain delivery evidence.");
}

public sealed class MigrationsOwnedCapStorage(ILogger<PostgreSqlStorageInitializer> logger,
    IOptions<PostgreSqlOptions> postgres,IOptions<CapOptions> cap) : PostgreSqlStorageInitializer(logger,postgres,cap)
{
    protected override string CreateDbTablesScript(string schema) => schema=="cap"
        ? """
            SELECT 1 FROM cap.published WHERE FALSE;
            SELECT 1 FROM cap.received WHERE FALSE;
            INSERT INTO cap.lock("Key","Instance","LastLockTime")
            VALUES (@PubKey,'',@LastLockTime),(@RecKey,'',@LastLockTime) ON CONFLICT DO NOTHING;
            """
        : throw new InvalidOperationException("Only the migrated, isolated CAP schema is supported.");
}
