
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Dapper;
using Npgsql;

namespace Coaequo.IntegrationTests.Mapping;

public sealed class MappingPublicationTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Draft_conflicts_pin_only_immutable_map_and_hold_unknown_status()
    {
        var ct = TestContext.Current.CancellationToken;
        var (queued, _) = await fixture.UploadAsync("fixture-mapping", """
            tms_id,emp_no,legal_name,st_cd,hire_date,source_version
            row-1,00012,Synthetic one,1,2026-01-02,91
            row-2,00013,Synthetic two,9,04/08/2026,92
            """,fixture.EngineerA,ct);
        var worker = new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);
        Assert.True(await worker.ProcessOneAsync(fixture.TenantA,ct));
        var reviews = new MappingReviewService(fixture.Store,fixture.Reader,new RuleMappingSuggestionService());
        var draft = await reviews.CreateAsync(fixture.EngineerA,new(queued.Id,"Fixture learner map"),ct);
        Assert.Null(await reviews.FindPublishedAsync(fixture.TenantA,draft.Id,draft.Revision,ct));
        var incomplete = await Assert.ThrowsAsync<SourceProblemException>(() =>
            reviews.PublishAsync(fixture.EngineerA,draft.Id,new(draft.Revision,"not ready"),ct));
        Assert.Equal("required_mapping_unresolved",incomplete.Code);

        async Task<Exception?> DecideConcurrently() => await Record.ExceptionAsync(() => reviews.DecideAsync(fixture.EngineerA,draft.Id,
            new("employeeNumber","Accept",draft.Revision,"Exact reviewed identity"),ct));
        var outcomes = await Task.WhenAll(DecideConcurrently(),DecideConcurrently());
        Assert.Single(outcomes,x=>x is null);
        var stale = Assert.IsType<SourceProblemException>(Assert.Single(outcomes,x=>x is not null));
        Assert.Equal("mapping_revision_conflict",stale.Code);

        var current = await reviews.GetAsync(fixture.TenantA,draft.Id,true,null,ct);
        foreach (var field in new[] {"legalName","status","sourceVersion"})
            current = await reviews.DecideAsync(fixture.EngineerA,draft.Id,new(field,"Accept",current.Revision,"Rule verified"),ct);
        var omit = await Assert.ThrowsAsync<SourceProblemException>(() =>
            reviews.PublishAsync(fixture.EngineerA,draft.Id,new(current.Revision,"Require optional decision"),ct));
        Assert.Equal("explicit_omission_required",omit.Code);
        current = await reviews.DecideAsync(fixture.EngineerA,draft.Id,new("hireDate","Defer",current.Revision,"Ambiguous format; do not write optional value"),ct);
        var preview = await reviews.PreviewAsync(fixture.TenantA,draft.Id,"status",current.Revision,ct);
        Assert.Equal((2,1,1),(preview.SampleCount,preview.Ready,preview.Held));
        Assert.Equal("unmapped_value",Assert.Single(preview.ProblemCounts).Code);
        var published = await reviews.PublishAsync(fixture.EngineerA,draft.Id,new(current.Revision,"All decisions reviewed"),ct);
        Assert.Empty(published.AllowedActions);
        var version = await reviews.FindPublishedAsync(fixture.TenantA,draft.Id,published.PublishedVersion!.Value,ct);
        Assert.NotNull(version);
        Assert.Equal(queued.Sha256,version.SnapshotHash);
        Assert.Equal(RuleMappingSuggestionService.PolicyVersion,version.PolicyVersion);
        Assert.Equal(published.Hash,version.Hash);
        Assert.DoesNotContain(version.Fields,x=>x.TargetField is "hireDate" or "loginEmail");

        var rows = await fixture.Reader.ReadPageAsync(new(fixture.TenantA,queued.Id),20,ct);
        var ready = TransformExecutor.Transform(version,rows[0]);
        Assert.Equal("00012",Assert.Single(ready,x=>x.TargetField=="employeeNumber").Value);
        Assert.Equal("Active",Assert.Single(ready,x=>x.TargetField=="status").Value);
        Assert.Equal(91L,Assert.Single(ready,x=>x.TargetField=="sourceVersion").Value);
        Assert.Equal(SourceValueKind.Value,Assert.Single(ready,x=>x.TargetField=="sourceVersion").Presence);
        Assert.Equal("unmapped_value",Assert.Single(TransformExecutor.Transform(version,rows[1]),x=>x.TargetField=="status").Problem);
        Assert.Null(await reviews.FindPublishedAsync(fixture.TenantB,draft.Id,version.Version,ct));

        await using var tx = await fixture.Store.OpenAsync(fixture.TenantA,ct);
        var dbProof = await Assert.ThrowsAsync<PostgresException>(()=>tx.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO mapping.mapping_decision(tenant_id,mapping_id,revision,target_field,decision,reason,actor_id)
            VALUES(@tenant,@id,@revision,'status','Defer','not a draft',@actor)
            """,new { tenant=fixture.TenantA,id=draft.Id,revision=version.Version+1,actor=fixture.ActorA },tx.Transaction,cancellationToken:ct)));
        Assert.Equal("42501",dbProof.SqlState);
    }
}
