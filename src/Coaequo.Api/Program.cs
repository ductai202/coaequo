using Coaequo.Api.Endpoints;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Platform.Application;
using Npgsql;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Reconciliation.Application;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
// OIDC callback query parameters and opaque tenant data are not HTTP diagnostics.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics",LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Authentication",LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.HttpClient",LogLevel.Warning);
if (args is ["--migrate"] or ["--migrate","--seed-synthetic"])
{
    if (args.Length==2 && !builder.Environment.IsDevelopment()) throw new InvalidOperationException("Synthetic bootstrap requires explicit Development profile.");
    await DatabaseMigrator.RunAsync(builder.Configuration);
    if (args.Length==2) await SyntheticBootstrap.RunAsync(builder.Configuration,builder.Environment.IsDevelopment());
    return;
}

builder.Services.AddSingleton<Store>();
builder.Services.AddSingleton<PlatformService>();
builder.Services.AddScoped<ReconciliationService>();
builder.AddSessionAuthentication();
builder.Services.AddSourcesMapping(builder.Configuration);
builder.Services.AddExecution(allowWorkerWrites:false);
builder.AddCapWakeup();
var telemetry = builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter("Coaequo"));
var traces = telemetry.WithTracing(t => t.AddSource("Coaequo")
    .AddAspNetCoreInstrumentation(o => o.Filter = c => c.Request.Path.StartsWithSegments("/health")));
if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    traces.WithTracing(t => t.AddOtlpExporter()).WithMetrics(m => m.AddOtlpExporter());
}

var app = builder.Build();
app.Use(async (context,next) =>
{
    try
    {
        await next(context);
    }
    catch (ScopeException ex) when (!context.Response.HasStarted)
    {
        await ErrorAsync(context,ex.StatusCode,ex.Code);
    }
    catch (TargetUnavailableException ex) when (!context.Response.HasStarted)
    {
        await ErrorAsync(context,503,ex.Code);
    }
    catch (NpgsqlException) when (!context.Response.HasStarted)
    {
        await ErrorAsync(context,503,"database_unavailable");
    }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        app.Logger.LogError("Coaequo request {TraceId} failed: {FailureType}",context.TraceIdentifier,ex.GetType().Name);
        await ErrorAsync(context,500,"internal_error");
    }
});
app.UseAuthentication();
app.Use(SessionEndpoints.AssignScopeAsync);
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (Store store, IConfiguration config, CancellationToken ct) =>
    await store.ReadyAsync(ct,checkIdentity:true)
        ? Results.Ok(new { status = "ready", signal = await CapSetup.BrokerSignalStatusAsync(config,ct) })
        : Results.Json(new { status = "unready", database = "unavailable" }, statusCode: 503));
var api = app.MapGroup("/api/v1").MapSession().MapWorkspace().MapPlatform().MapPlans().MapReconciliation().MapConflicts().MapBundlePlans().MapBundleApprovals();
api.MapSourcesMapping();
app.Map("/api/{**unmatched}", () => Results.NotFound());
app.MapFallbackToFile("index.html");
app.Run();

static Task ErrorAsync(HttpContext context,int status,string code)
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Problem(statusCode:status, extensions: new Dictionary<string, object?>
    {
        ["code"]=code,["traceId"]=context.TraceIdentifier
    }).ExecuteAsync(context);
}

namespace Coaequo.Api
{
    public sealed class ApiMarker;
}
