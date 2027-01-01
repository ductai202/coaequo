using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

/// <summary>016: inert typed wire evidence foundation. Existing V2 dispatch guards remain closed.</summary>
[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class BundleExecutionEvidenceMigration : Migration
{
    public const string Id="20261231001600_BundleExecutionEvidence";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"016_bundle_execution_evidence.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
