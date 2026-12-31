using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class ApprovalRenewalMigration : Migration
{
    public const string Id="20261230001000_ApprovalRenewal";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"010_approval_renewal.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
