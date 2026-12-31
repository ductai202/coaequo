
using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Mapping.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration("20261230000300_Mapping")]
public sealed class MappingMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder, "003_mapping.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Use a reviewed forward migration or restore.");
}
