using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Execution.Infrastructure;

[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class DependencyScopeMigration:Migration
{
    public const string Id="20261231001400_DependencyScope";
    protected override void Up(MigrationBuilder migrationBuilder)=>MigrationScripts.Apply(migrationBuilder,"014_dependency_scope.sql");
    protected override void Down(MigrationBuilder migrationBuilder)=>throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
