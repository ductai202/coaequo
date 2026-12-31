using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class StateGuardsMigration : Migration
{
    public const string Id="20261230000600_StateGuards";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"006_state_guards.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Use a reviewed forward migration or restore.");
}
