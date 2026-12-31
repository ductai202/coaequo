using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class EntityLinkMigration : Migration
{
    public const string Id="20261230000700_EntityLink";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"007_entity_link.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Retain target identity provenance.");
}
