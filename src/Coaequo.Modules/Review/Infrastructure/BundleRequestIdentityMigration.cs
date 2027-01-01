using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Review.Infrastructure;

/// <summary>015a: immutable exact request identity; no new execution authority.</summary>
[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class BundleRequestIdentityMigration : Migration
{
    public const string Id = "20261231001510_BundleRequestIdentity";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder, "015a_bundle_request_identity.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
