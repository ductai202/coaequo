namespace Coaequo.TargetSimulator;

internal static class TypedTargetEndpoints
{
    internal static void MapTypedSimulator(this WebApplication app)
    {
        var group = app.MapGroup("/sim/v2/{slug}");
        group.MapGet("/capabilities", Capabilities);
        group.MapGet("/entities/{kind}/{identity}", GetAsync);
        group.MapPut("/entities/{kind}/{identity}", PutAsync);

        if (app.Services.GetRequiredService<SimulatorOptions>().FaultTokenHash is not null)
            MapFaults(app.MapGroup("/_faults/v2/{slug}"));
    }

    private static IResult Capabilities(string slug, HttpRequest request, SimulatorOptions options) =>
        options.Authorize(request, slug) is not { } ns ? Problem(404, "namespace_not_found")
            : Results.Ok(new
            {
                CanonicalNamespaceId = ns.Id,
                IdentityContractRevision = TypedTargetWire.IdentityRevision,
                ns.SupportsIdempotency,
                IdempotencyRetentionSeconds = ns.SupportsIdempotency ? options.IdempotencyRetentionSeconds : 0,
                AtomicPreconditions = ns.SupportsIdempotency,
                AtomicParentPreconditions = ns.SupportsIdempotency,
                AbsenceProvesNoInFlight = false,
                WritableEntityKinds = ns.SupportsIdempotency ? new[] { TypedTargetWire.Course, TypedTargetWire.Enrollment } : Array.Empty<string>()
            });

    private static async Task<IResult> GetAsync(string slug, string kind, string identity, HttpRequest request,
        SimulatorOptions options, TypedTargetStore store, CancellationToken ct)
    {
        if (options.Authorize(request, slug) is not { } ns)
            return Problem(404, "namespace_not_found");
        if (!TypedTargetWire.IsEntityKind(kind))
            return Problem(404, "entity_kind_not_found");
        if (!TypedTargetWire.IsCanonicalIdentity(identity))
            return Problem(400, "invalid_identity");
        return Results.Ok(await store.LookupAsync(ns, kind, identity, ct));
    }

    private static async Task<IResult> PutAsync(string slug, string kind, string identity, HttpContext context,
        SimulatorOptions options, TypedTargetStore store, FaultScenarioController faults, IHostApplicationLifetime lifetime)
    {
        if (options.Authorize(context.Request, slug) is not { } ns)
            return Problem(404, "namespace_not_found");
        if (!TypedTargetWire.IsEntityKind(kind))
            return Problem(404, "entity_kind_not_found");
        if (!ns.SupportsIdempotency)
            return Problem(409, TypedTargetStore.UnsupportedWrite(kind));
        var parsed = await TypedTargetWire.ParseAsync(context.Request, kind, identity, context.RequestAborted);
        if (parsed.Write is not { } write)
            return Problem(parsed.Status, parsed.Code!);

        // Match V1's transport model: cancellation of the caller is not proof that target work did not commit.
        // The explicit synthetic fault barrier is before acquiring any transaction lock or checking parents.
        var ct = lifetime.ApplicationStopping;
        var scenario = faults.Take(ns, FaultIdentity(kind, identity));
        try
        {
            scenario?.BeforeCommit.TrySetResult();
            if (scenario is not null)
                await scenario.WaitForReleaseAsync(ct);

            var result = await store.ApplyAsync(ns, write, options.IdempotencyRetentionSeconds, ct);
            if (result.Receipt is null)
            {
                var code = result.Rejection!;
                return Problem(code is "precondition_failed" or "parent_precondition_failed" ? 412 : 409, code);
            }
            scenario?.AfterCommit.TrySetResult();
            if (result.Replay)
                context.Response.Headers["X-Effect-Replayed"] = "true";
            return Results.Ok(result.Receipt);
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

    private static void MapFaults(RouteGroupBuilder group)
    {
        group.AddEndpointFilter((invocation, next) =>
        {
            var context = invocation.HttpContext;
            var options = context.RequestServices.GetRequiredService<SimulatorOptions>();
            var slug = context.Request.RouteValues["slug"]?.ToString();
            if (options.FaultTokenHash is not { } hash || !SimulatorOptions.MatchesToken(context.Request, hash)
                || slug is null || !options.Namespaces.TryGetValue(slug, out var ns) || !ns.SupportsIdempotency)
                return ValueTask.FromResult<object?>(Problem(404, "fault_route_not_found"));

            context.Items[typeof(TypedTargetEndpoints)] = ns;
            return next(invocation);
        });
        group.MapPost("/scenarios/{kind}/{identity}", (string kind, string identity, HttpContext context, FaultScenarioController faults) =>
        {
            if (!TypedTargetWire.IsEntityKind(kind) || !TypedTargetWire.IsCanonicalIdentity(identity))
                return Problem(400, "invalid_fault_identity");
            var scenario = faults.Arm(FaultNamespace(context), FaultIdentity(kind, identity), FaultMode.HoldBeforeCommit);
            return scenario is null ? Problem(409, "scenario_busy")
                : Results.Json(new { scenarioId = scenario.Id }, statusCode: 201);
        });
        group.MapGet("/scenarios/{kind}/{identity}/{scenarioId:guid}/wait", async (string kind, string identity, Guid scenarioId,
            HttpContext context, FaultScenarioController faults, CancellationToken ct) =>
        {
            var scenario = FindFault(context, faults, kind, identity, scenarioId);
            if (scenario is null)
                return Problem(404, "scenario_not_found");
            try
            {
                await scenario.BeforeCommit.Task.WaitAsync(TimeSpan.FromSeconds(12), ct);
                return Results.Ok(new { phase = "beforeCommit" });
            }
            catch (TimeoutException)
            {
                return Problem(408, "scenario_not_reached");
            }
        });
        group.MapPost("/scenarios/{kind}/{identity}/{scenarioId:guid}/release", (string kind, string identity, Guid scenarioId,
            HttpContext context, FaultScenarioController faults) =>
        {
            var scenario = FindFault(context, faults, kind, identity, scenarioId);
            if (scenario is null)
                return Problem(404, "scenario_not_found");
            scenario.Release();
            return Results.NoContent();
        });
    }

    private static FaultScenario? FindFault(HttpContext context, FaultScenarioController faults, string kind, string identity, Guid id) =>
        TypedTargetWire.IsEntityKind(kind) && TypedTargetWire.IsCanonicalIdentity(identity)
            ? faults.Find(FaultNamespace(context), FaultIdentity(kind, identity), id)
            : null;

    private static string FaultIdentity(string kind, string identity) => $"v2:{kind}:{identity}";
    private static TargetNamespace FaultNamespace(HttpContext context) =>
        (TargetNamespace)context.Items[typeof(TypedTargetEndpoints)]!;
    private static IResult Problem(int statusCode, string code) => Results.Json(new { code }, statusCode: statusCode);
}
