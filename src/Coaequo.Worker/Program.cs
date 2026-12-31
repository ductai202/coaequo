using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.Worker.Jobs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using DotNetCore.CAP.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("System.Net.Http.HttpClient",LogLevel.Warning);
builder.Services.AddSingleton<Store>();
builder.Services.AddSourcesMapping(builder.Configuration);
builder.Services.AddExecution(allowWorkerWrites:true);
builder.Services.AddSingleton<WakeupPulse>();
builder.Services.AddSingleton<WorkSubscriber>();
builder.Services.AddHostedService<WorkLoop>();
var capConnection=builder.Configuration.GetConnectionString("Cap");
var broker=builder.Configuration.GetSection("Coaequo:Cap");
if (!string.IsNullOrWhiteSpace(capConnection) && broker["HostName"] is not null)
{
    builder.Services.AddCap(cap =>
    {
        cap.UsePostgreSql(o=>{o.ConnectionString=capConnection;o.Schema="cap";});
        cap.UseRabbitMQ(o=>
        {
            o.HostName=broker["HostName"]!;
            o.Port=broker.GetValue("Port",5672);
            o.UserName=broker["UserName"]!;
            o.Password=broker["Password"]!;
        });
        cap.UseStorageLock=true;
        cap.FailedRetryCount=20;
    });
    builder.Services.AddSingleton<IStorageInitializer,MigrationsOwnedCapStorage>();
}
var telemetry=builder.Services.AddOpenTelemetry().WithMetrics(m=>m.AddMeter("Coaequo")).WithTracing(t=>t.AddSource("Coaequo"));
if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.WithMetrics(m=>m.AddOtlpExporter()).WithTracing(t=>t.AddOtlpExporter());
}

var app = builder.Build();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (Store store, IHostApplicationLifetime life, CancellationToken ct) =>
    !life.ApplicationStopping.IsCancellationRequested && await store.ReadyAsync(ct,checkDiscovery:true)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "unready" }, statusCode: 503));
app.Run();

namespace Coaequo.Worker
{
    public sealed class WorkerMarker;
}
