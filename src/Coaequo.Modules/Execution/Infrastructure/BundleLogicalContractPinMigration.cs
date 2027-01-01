using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

/// <summary>016a-1: explicit immutable draft contract pin; still logical-v1 only.</summary>
[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class BundleLogicalContractPinMigration : Migration
{
    public const string Id="20261231001610_BundleLogicalContractPin";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"016a_bundle_logical_contract_pin.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
