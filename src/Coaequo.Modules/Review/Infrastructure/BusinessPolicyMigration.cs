using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Review.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class BusinessPolicyMigration : Migration
{
    public const string Id = "20261231001200_BusinessPolicy";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder,"012_business_policy.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
