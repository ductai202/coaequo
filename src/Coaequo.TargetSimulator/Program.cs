using Coaequo.TargetSimulator;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// In synthetic demos even route identities and raw payloads are not written to request logs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None);
builder.Services.AddSingleton(services => SimulatorOptions.Bind(
    services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IHostEnvironment>()));
builder.Services.AddSingleton(services =>
{
    var connectionString = new NpgsqlConnectionStringBuilder(services.GetRequiredService<SimulatorOptions>().ConnectionString)
    {
        ApplicationName = "Coaequo.TargetSimulator",
        IncludeErrorDetail = false,
        LogParameters = false,
        Timeout = 5,
        CommandTimeout = 10,
        MaxPoolSize = 16
    };
    return NpgsqlDataSource.Create(connectionString.ConnectionString);
});
builder.Services.AddSingleton<LearnerStore>();
builder.Services.AddSingleton<TypedTargetStore>();
builder.Services.AddSingleton<FaultScenarioController>();

var app = builder.Build();
app.UseExceptionHandler(error => error.Run(async context =>
{
    context.Response.StatusCode = 503;
    await context.Response.WriteAsJsonAsync(new { code = "target_fault" }, context.RequestAborted);
}));
var options = app.Services.GetRequiredService<SimulatorOptions>();
await app.Services.GetRequiredService<LearnerStore>().InitializeAsync(options.Namespaces.Values, app.Lifetime.ApplicationStopping);
app.MapSimulator();
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    await app.Services.GetRequiredService<TypedTargetStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
    app.MapTypedSimulator();
}
await app.RunAsync();
