
using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Sources.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration("20261230000200_Sources")]
public sealed class SourcesMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder, "002_sources.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Use a reviewed forward migration or restore.");
}
