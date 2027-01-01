using Coaequo.Modules.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Coaequo.Modules.Review.Infrastructure;

/// <summary>015b: audit-only learner merge candidate receipt; Held remains non-executable.</summary>
[DbContext(typeof(CoaequoDbContext))]
[Migration(Id)]
public sealed class ConflictMergeCandidateMigration : Migration
{
    public const string Id = "20261231001520_ConflictMergeCandidate";
    protected override void Up(MigrationBuilder migrationBuilder) => MigrationScripts.Apply(migrationBuilder,"015b_conflict_merge_candidate.sql");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Apply a reviewed forward migration or restore.");
}
