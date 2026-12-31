using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class WorkIndexesMigration : Migration
{
    public const string Id="20261230000900_WorkIndexes";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"009_work_indexes.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Apply a reviewed forward tuning migration.");
}
