
using System.Security.Cryptography;
using System.Text;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Coaequo.IntegrationTests.Persistence;

public sealed class TenantFairAdmissionTests(SourcesIntegrationFixture data) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Bounded_noisy_tenant_does_not_monopolize_scheduler_or_leave_rejected_dataset()
    {
        var ct=TestContext.Current.CancellationToken;
        var settings=await AdmissionFixtureSettings.CreateAsync(data,ct);
        await using var schedulerHost=AdmissionFixtureSettings.BuildScheduler(settings,data);
        var scheduler=schedulerHost.GetRequiredService<IWorkScheduler>();
        var service=data.Service;
        var a=await service.CreateConnectionAsync(data.EngineerA,new("A busy source","CsvSource"),ct);
        var b=await service.CreateConnectionAsync(data.EngineerB,new("B small source","CsvSource"),ct);
        var backlog=new List<Guid>();
        for (int i=0;i<4;i++)
            backlog.Add(await Queue(data.EngineerA,a.Id,$"A-{i}",ct));
        var overloaded=await Assert.ThrowsAsync<SourceProblemException>(()=>Queue(data.EngineerA,a.Id,"A-rejected",ct));
        Assert.Equal((429,"import_queue_full"),(overloaded.StatusCode,overloaded.Code));
        var admittedA=await service.ListDatasetsAsync(data.TenantA,null,20,true,ct);
        Assert.Equal(4,admittedA.Count);
        Assert.DoesNotContain(admittedA,d=>d.Name=="A-rejected");
        var small=await Queue(data.EngineerB,b.Id,"B-1",ct);

        // Metadata-only old hints represent rows left by earlier completed/unavailable jobs.
        await using (var owner=new NpgsqlConnection(data.Owner))
        {
            await owner.OpenAsync(ct);
            await owner.ExecuteAsync(new CommandDefinition("""
                INSERT INTO access.tenant(id,name)
                SELECT ('00000000-0000-4000-8000-'||lpad(i::text,12,'0'))::uuid,'Stale metadata fixture'
                FROM generate_series(1,20) i;
                INSERT INTO execution.work_discovery(tenant_id,kind,oldest_ready)
                SELECT ('00000000-0000-4000-8000-'||lpad(i::text,12,'0'))::uuid,'execute',clock_timestamp()-interval '1 hour'
                FROM generate_series(1,20) i;
                """,cancellationToken:ct));
        }

        bool bComplete=false;
        for (int i=0;i<5&&!bComplete;i++)
        {
            await scheduler.RunOneAsync(ct);
            bComplete=(await service.GetProfileAsync(data.TenantB,small,true,ct)).Complete;
        }
        Assert.True(bComplete);
        var remaining=0;
        foreach (var id in backlog)
            if (!(await service.GetProfileAsync(data.TenantA,id,true,ct)).Complete) remaining++;
        Assert.True(remaining>0,"Tenant B must progress before the four-job A backlog drains.");

        await using var metadata=new NpgsqlConnection(settings.GetConnectionString("Discovery"));
        await metadata.OpenAsync(ct);
        Assert.True(await metadata.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM execution.work_discovery",cancellationToken:ct))>0);
        var denied=await Assert.ThrowsAsync<PostgresException>(()=>metadata.ExecuteScalarAsync<long>(
            new CommandDefinition("SELECT count(*) FROM sources.source_record",cancellationToken:ct)));
        Assert.Equal("42501",denied.SqlState);

        async Task<Guid> Queue(CurrentScope scope,Guid connection,string name,CancellationToken token)
        {
            await using var input=new MemoryStream(Encoding.UTF8.GetBytes($"tms_id,emp_no,legal_name\n{name},001,Synthetic"));
            await using var raw=await RawFile.ReadAsync(input,data.Limits.MaxUploadBytes,token);
            return (await service.UploadAsync(scope,name,connection,new("utf-8",','),raw,null,token)).Id;
        }
    }

    [Fact]
    public async Task Durable_slots_limit_global_tenant_and_namespace_and_reject_foreign_release()
    {
        var ct=TestContext.Current.CancellationToken;
        var tenantC=Guid.NewGuid();var tenantD=Guid.NewGuid();var tenantE=Guid.NewGuid();
        await using (var owner=new NpgsqlConnection(data.Owner))
        {
            await owner.OpenAsync(ct);
            await owner.ExecuteAsync(new CommandDefinition("""
                INSERT INTO access.tenant(id,name) VALUES (@tenantC,'C'),(@tenantD,'D'),(@tenantE,'E');
                """,new {tenantC,tenantD,tenantE},cancellationToken:ct));
        }

        var namespaceA=Guid.NewGuid();var aClaim=Guid.NewGuid();var namespaceB=Guid.NewGuid();
        var first=await Acquire(data.TenantA,namespaceA,aClaim);
        Assert.NotNull(first);
        for (int i=0;i<8;i++)
            Assert.Null(await Acquire(data.TenantA,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Null(await Acquire(data.TenantB,namespaceA,Guid.NewGuid()));
        var bClaim=Guid.NewGuid();
        Assert.NotNull(await Acquire(data.TenantB,namespaceB,bClaim));
        await using (var wrong=await data.Store.OpenAsync(data.TenantB,ct))
        {
            await wrong.Connection.ExecuteAsync(new CommandDefinition(
                "SELECT execution.release_slot(@aClaim)",new {aClaim},wrong.Transaction,cancellationToken:ct));
            await wrong.CommitAsync(ct);
        }
        Assert.Null(await Acquire(data.TenantA,Guid.NewGuid(),Guid.NewGuid()));
        // Distinct C and D fill the remaining two global slots; E is refused without another lease.
        Assert.NotNull(await Acquire(tenantC,Guid.NewGuid(),Guid.NewGuid()));
        Assert.NotNull(await Acquire(tenantD,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Null(await Acquire(tenantE,Guid.NewGuid(),Guid.NewGuid()));
        await using (var correct=await data.Store.OpenAsync(data.TenantA,ct))
        {
            await correct.Connection.ExecuteAsync(new CommandDefinition(
                "SELECT execution.release_slot(@aClaim)",new {aClaim},correct.Transaction,cancellationToken:ct));
            await correct.CommitAsync(ct);
        }
        Assert.Equal(first,await Acquire(tenantE,Guid.NewGuid(),Guid.NewGuid()));

        async Task<int?> Acquire(Guid tenant,Guid target,Guid claim)
        {
            await using var tx=await data.Store.OpenAsync(tenant,ct);
            var result=await tx.Connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT execution.acquire_slot(@target,@claim,120)",new {target,claim},tx.Transaction,cancellationToken:ct));
            await tx.CommitAsync(ct);
            return result;
        }
    }
}
