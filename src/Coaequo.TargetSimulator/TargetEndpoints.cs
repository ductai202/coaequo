namespace Coaequo.TargetSimulator;

internal static class TargetEndpoints
{
    public static void MapSimulator(this WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet("/health/ready", async (LearnerStore store, CancellationToken ct) =>
        {
            try
            {
                return await store.ReadyAsync(ct) ? Results.Ok(new { status = "ready" }) : Problem(503, "target_unready");
            }
            catch (Exception exception) when (exception is Npgsql.NpgsqlException or TimeoutException)
            {
                return Problem(503, "target_unready");
            }
        });

        var group = app.MapGroup("/sim/v1/{slug}");
        group.MapGet("/capabilities", Capabilities);
        group.MapGet("/learners/{identity}", GetLearnerAsync);
        group.MapPut("/learners/{identity}", PutLearnerAsync);
        if (app.Services.GetRequiredService<SimulatorOptions>().FaultTokenHash is not null)
            MapFaultControls(app.MapGroup("/_faults/v1/{slug}"));
    }

    private static IResult Capabilities(string slug, HttpRequest request, SimulatorOptions options) =>
        options.Authorize(request, slug) is not { } ns ? Problem(404, "namespace_not_found")
            : Results.Ok(new TargetCapabilities(ns.Id, TargetWire.IdentityRevision, ns.SupportsIdempotency,
                ns.SupportsIdempotency ? options.IdempotencyRetentionSeconds : 0,
                AtomicPreconditions: ns.SupportsIdempotency, AbsenceProvesNoInFlight: false));

    private static async Task<IResult> GetLearnerAsync(string slug, string identity, HttpRequest request, SimulatorOptions options,
        LearnerStore store, CancellationToken ct)
    {
        if (options.Authorize(request, slug) is not { } ns)
            return Problem(404, "namespace_not_found");
        if (!TargetWire.IsCanonicalIdentity(identity))
            return Problem(400, "invalid_identity");
        return Results.Ok(await store.LookupAsync(ns, identity, ct));
    }

    private static async Task<IResult> PutLearnerAsync(string slug, string identity, HttpContext context, SimulatorOptions options,
        LearnerStore store, FaultScenarioController faults, IHostApplicationLifetime lifetime)
    {
        if (options.Authorize(context.Request, slug) is not { } ns)
            return Problem(404, "namespace_not_found");
        var parsed = await TargetWire.ParseWriteAsync(context.Request, identity, context.RequestAborted);
        if (parsed.Write is not { } write)
            return Problem(parsed.Status, parsed.Code!);

        // A target can accept work independently of the caller's connection. Only its own shutdown cancels after intake.
        var ct = lifetime.ApplicationStopping;
        var preparation = await store.ObserveDispatchAsync(ns, write, ct);
        if (preparation.Rejection is { } problem)
            return Rejection(problem);
        var scenario = faults.Take(ns, identity);
        try
        {
            scenario?.BeforeCommit.TrySetResult();
            if (scenario?.Mode is FaultMode.HoldBeforeCommit or FaultMode.HoldBeforeCommitThenDisconnect)
                await scenario.WaitForReleaseAsync(ct);
            if (scenario?.Mode == FaultMode.RejectBeforeCommit)
                return Problem(503, "target_rejected_before_commit");

            var outcome = await store.ApplyAsync(ns, write, preparation,
                hide: scenario?.Mode == FaultMode.CommitHiddenThenDisconnect, options.IdempotencyRetentionSeconds, ct);
            if (outcome.Receipt is null)
                return Rejection(outcome.Rejection!);
            scenario?.AfterCommit.TrySetResult();
            if (scenario?.Mode == FaultMode.HoldAfterCommitThenDisconnect)
                await scenario.WaitForReleaseAsync(ct);

            if (scenario?.Mode is FaultMode.CommitThenDisconnect or FaultMode.HoldBeforeCommitThenDisconnect
                or FaultMode.HoldAfterCommitThenDisconnect or FaultMode.CommitHiddenThenDisconnect)
            {
                context.Abort();
                return Results.Empty;
            }

            if (outcome.Replay)
                context.Response.Headers["X-Effect-Replayed"] = "true";
            return Results.Ok(outcome.Receipt);
        }
        catch (TimeoutException) when (scenario is not null)
        {
            return Problem(503, "target_fault_wait_expired");
        }
        finally
        {
            scenario?.Finish();
        }
    }

    private static IResult Rejection(string code) =>
        Problem(code == "precondition_failed" ? 412 : 409, code);

    private static void MapFaultControls(RouteGroupBuilder group)
    {
        group.AddEndpointFilter((invocation, next) =>
        {
            var options = invocation.HttpContext.RequestServices.GetRequiredService<SimulatorOptions>();
            var slug = invocation.HttpContext.Request.RouteValues["slug"]?.ToString();
            if (options.FaultTokenHash is not { } hash || !SimulatorOptions.MatchesToken(invocation.HttpContext.Request, hash)
                || slug is null || !options.Namespaces.TryGetValue(slug, out var ns))
                return ValueTask.FromResult<object?>(Problem(404, "fault_route_not_found"));

            invocation.HttpContext.Items[typeof(TargetNamespace)] = ns;
            return next(invocation);
        });

        group.MapPost("/scenarios/{identity}", (string identity, FaultRequest body, HttpContext context, FaultScenarioController faults) =>
        {
            if (!TargetWire.IsCanonicalIdentity(identity))
                return Problem(400, "invalid_identity");
            if (body.Mode is null || !Enum.TryParse<FaultMode>(body.Mode, ignoreCase: true, out var mode)
                || !Enum.IsDefined(mode) || mode.ToString().Length != body.Mode.Length)
                return Problem(400, "invalid_fault_mode");

            var scenario = faults.Arm(FaultNamespace(context), identity, mode);
            return scenario is null ? Problem(409, "scenario_busy")
                : Results.Json(new { scenarioId = scenario.Id }, statusCode: 201);
        });
        group.MapGet("/scenarios/{identity}/{scenarioId:guid}/wait", async (string identity, Guid scenarioId, string phase,
            HttpContext context, FaultScenarioController faults, CancellationToken ct) =>
        {
            var scenario = faults.Find(FaultNamespace(context), identity, scenarioId);
            if (scenario is null)
                return Problem(404, "scenario_not_found");
            var reached = phase switch
            {
                "beforeCommit" => scenario.BeforeCommit.Task,
                "afterCommit" => scenario.AfterCommit.Task,
                _ => null
            };
            if (reached is null)
                return Problem(400, "invalid_fault_phase");
            try
            {
                await reached.WaitAsync(TimeSpan.FromSeconds(12), ct);
                return Results.Ok(new { phase });
            }
            catch (TimeoutException)
            {
                return Problem(408, "scenario_not_reached");
            }
        });
        group.MapPost("/scenarios/{identity}/{scenarioId:guid}/release", (string identity, Guid scenarioId, HttpContext context,
            FaultScenarioController faults) =>
        {
            var scenario = faults.Find(FaultNamespace(context), identity, scenarioId);
            if (scenario is null)
                return Problem(404, "scenario_not_found");
            scenario.Release();
            return Results.NoContent();
        });
        group.MapPost("/visibility/{identity}/reveal", async (string identity, HttpContext context, LearnerStore store, CancellationToken ct) =>
            TargetWire.IsCanonicalIdentity(identity)
                ? Results.Ok(new { revealed = await store.RevealAsync(FaultNamespace(context), identity, ct) })
                : Problem(400, "invalid_identity"));
        group.MapGet("/stats/{identity}", async (string identity, HttpContext context, LearnerStore store, CancellationToken ct) =>
            TargetWire.IsCanonicalIdentity(identity)
                ? Results.Ok(await store.StatsAsync(FaultNamespace(context), identity, ct))
                : Problem(400, "invalid_identity"));
    }

    private static TargetNamespace FaultNamespace(HttpContext context) => (TargetNamespace)context.Items[typeof(TargetNamespace)]!;
    private static IResult Problem(int statusCode, string code) => Results.Json(new { code }, statusCode: statusCode);
    private sealed record FaultRequest(string? Mode);
}
