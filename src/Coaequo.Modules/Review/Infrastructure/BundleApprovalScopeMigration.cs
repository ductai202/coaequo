using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Review.Infrastructure;

/// <summary>015: V2 immutable bundle approval scope, ADR0051 pre-dispatch renewal, and policy-change successor transfer.</summary>
[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class BundleApprovalScopeMigration : Migration
{
    public const string Id = "20261231001500_BundleApprovalScope";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder, "015_bundle_approval_scope.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
