using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Reconciliation.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class ReconciliationMigration : Migration
{
    public const string Id="20261230000500_Reconciliation";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"005_reconciliation.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Use approved recovery, not rollback of remote effects.");
}
