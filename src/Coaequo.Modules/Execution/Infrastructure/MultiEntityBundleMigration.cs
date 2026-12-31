using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class MultiEntityBundleMigration : Migration
{
    public const string Id = "20261231001100_MultiEntityBundle";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder, "011_multi_entity_bundle.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
