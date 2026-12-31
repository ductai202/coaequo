
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Security.Cryptography;
using Coaequo.Api;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using DotNetCore.CAP;
using DotNetCore.CAP.Persistence;
using Microsoft.Extensions.Hosting;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Coaequo.IntegrationTests.Persistence;

public sealed class DegradedWorkAdmissionTests(SourcesIntegrationFixture data) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Rabbit_outage_keeps_postgres_ready_outbox_and_sweep_authoritative()
    {
        var ct=TestContext.Current.CancellationToken;
        var user="coaequo-fixture";
        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await using var rabbit=new ContainerBuilder("rabbitmq:4.3.9-alpine")
            .WithEnvironment("RABBITMQ_DEFAULT_USER",user)
            .WithEnvironment("RABBITMQ_DEFAULT_PASS",password)
            .WithPortBinding(5672,true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilExternalTcpPortIsAvailable(5672))
            .Build();
        await rabbit.StartAsync(ct);
        var settings=await AdmissionFixtureSettings.CreateAsync(data,ct);
        settings["Coaequo:Cap:HostName"]=rabbit.Hostname;
        settings["Coaequo:Cap:Port"]=rabbit.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["Coaequo:Cap:UserName"]=user;
        settings["Coaequo:Cap:Password"]=password;
        using var app=new WebApplicationFactory<ApiMarker>().WithWebHostBuilder(b=>b.ConfigureAppConfiguration((_,c)=>
            c.AddConfiguration(settings)));
        using var client=app.CreateClient();
        using (var health=await client.GetAsync("/health/ready",ct))
        {
            Assert.Equal(HttpStatusCode.OK,health.StatusCode);
            var status=await health.Content.ReadFromJsonAsync<Health>(ct);
            Assert.Equal("reachable",status!.Signal);
        }

        // Minimal-host WebApplicationFactory late config suffices for the runtime health probe,
        // not conditional startup registrations. Explicitly build CAP with the exact local/test
        // settings before its host starts, using the same app services and migrated storage.
        var signalBuilder=Host.CreateApplicationBuilder();
        signalBuilder.Configuration.AddConfiguration(settings);
        signalBuilder.Services.AddSingleton<Store>();
        signalBuilder.Services.AddSourcesMapping(signalBuilder.Configuration);
        signalBuilder.Services.AddExecution(allowWorkerWrites:false);
        signalBuilder.Services.AddCap(cap=>
        {
            cap.UsePostgreSql(o=>{o.ConnectionString=settings.GetConnectionString("Cap")!;o.Schema="cap";});
            cap.UseRabbitMQ(o=>{o.HostName=rabbit.Hostname;o.Port=rabbit.GetMappedPublicPort(5672);o.UserName=user;o.Password=password;});
            cap.UseStorageLock=true;
            cap.FailedRetryCount=20;
        });
        signalBuilder.Services.AddSingleton<IStorageInitializer,MigrationsOwnedCapStorage>();
        using var signalHost=signalBuilder.Build();
        await signalHost.StartAsync(ct);
        Assert.NotNull(signalHost.Services.GetRequiredService<ICapPublisher>());

        // Stop a real broker, including any live TCP connections, not a mock error flag.
        await rabbit.StopAsync(ct);
        using (var health=await client.GetAsync("/health/ready",ct))
        {
            Assert.Equal(HttpStatusCode.OK,health.StatusCode);
            var status=await health.Content.ReadFromJsonAsync<Health>(ct);
            Assert.Equal("degraded",status!.Signal);
        }

        var service=signalHost.Services.GetRequiredService<SourcesService>();
        var conn=await service.CreateConnectionAsync(data.EngineerA,new("degraded fixture","CsvSource"),ct);
        await using var bytes=new MemoryStream(Encoding.UTF8.GetBytes("tms_id,emp_no,legal_name\nsrc1,001,Synthetic"));
        await using var raw=await RawFile.ReadAsync(bytes,data.Limits.MaxUploadBytes,ct);
        var upload=await service.UploadAsync(data.EngineerA,"degraded dataset",conn.Id,new("utf-8",','),raw,null,ct);
        Assert.Equal("Importing",upload.Status);
        await using (var sql=new NpgsqlConnection(data.Owner))
        {
            await sql.OpenAsync(ct);
            var evidence=await sql.QuerySingleAsync<(long Hints,long Published)>(new CommandDefinition("""
                SELECT (SELECT count(*) FROM execution.work_discovery WHERE tenant_id=@tenant AND kind='import'),
                       (SELECT count(*) FROM cap.published WHERE "Name"=@topic)
                """,new {tenant=data.TenantA,topic=DurableWorkSignal.Topic},cancellationToken:ct));
            Assert.Equal((1L,1L),evidence);
        }

        await using var schedulerHost=AdmissionFixtureSettings.BuildScheduler(settings,data);
        var scheduler=schedulerHost.GetRequiredService<IWorkScheduler>();
        Assert.True(await scheduler.RunOneAsync(ct));
        var sealedProfile=await data.Service.GetProfileAsync(data.TenantA,upload.Id,true,ct);
        Assert.True(sealedProfile.Complete);
        Assert.Equal((1L,1L,0L),(sealedProfile.Snapshot.Read,sealedProfile.Snapshot.Accepted,sealedProfile.Snapshot.Rejected));

        // Broker comes back; duplicate wakeup publications and repeated sweeps must not repeat durable work.
        await rabbit.StartAsync(ct);
        var signals=signalHost.Services.GetRequiredService<DurableWorkSignal>();
        for (int i=0;i<2;i++)
        {
            await using var tx=await data.Store.OpenAsync(data.TenantA,ct);
            await signals.PublishAndCommitAsync(tx,"import",ct);
        }
        Assert.False(await scheduler.RunOneAsync(ct));
        Assert.False(await scheduler.RunOneAsync(ct));
        var current=await data.Service.GetProfileAsync(data.TenantA,upload.Id,true,ct);
        Assert.Equal(sealedProfile.Snapshot.Revision,current.Snapshot.Revision);
        Assert.Single(await data.Reader.ReadPageAsync(new(data.TenantA,upload.Id),2,ct));
        await signalHost.StopAsync(ct);
    }

    private sealed record Health(string Status,string Signal);
}

internal static class AdmissionFixtureSettings
{
    internal static async Task<IConfigurationRoot> CreateAsync(SourcesIntegrationFixture data,CancellationToken ct)
    {
        string password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await using var admin=new NpgsqlConnection(data.Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync(new CommandDefinition($"""
            ALTER ROLE coaequo_discovery LOGIN PASSWORD '{password}';
            ALTER ROLE coaequo_identity LOGIN PASSWORD '{password}';
            ALTER ROLE coaequo_cap LOGIN PASSWORD '{password}';
            """,cancellationToken:ct));
        return new ConfigurationBuilder().AddConfiguration(data.Config).AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ConnectionStrings:Discovery"]=Role("coaequo_discovery"),
            ["ConnectionStrings:Identity"]=Role("coaequo_identity"),
            ["ConnectionStrings:Cap"]=Role("coaequo_cap"),
            ["Coaequo:Pool:App"]="1",
            ["Coaequo:Execution:DispatchEnabled"]="false"
        }).Build();

        string Role(string username)=>new NpgsqlConnectionStringBuilder(data.Owner)
        {Username=username,Password=password,Timeout=2}.ConnectionString;
    }

    internal static ServiceProvider BuildScheduler(IConfiguration settings,SourcesIntegrationFixture data)
    {
        var services=new ServiceCollection();
        services.AddSingleton<IConfiguration>(settings);
        services.AddSingleton<Store>();
        services.AddSourcesMapping(settings);
        services.AddExecution(allowWorkerWrites:true);
        services.AddSingleton<IRawObjectStore>(data.Objects);
        services.AddLogging();
        return services.BuildServiceProvider();
    }
}
