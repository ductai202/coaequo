using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class ExecutionMigration : Migration
{
    public const string Id = "20261230000400_Execution";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder,"004_execution.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Use a reviewed forward migration or restore.");
}
