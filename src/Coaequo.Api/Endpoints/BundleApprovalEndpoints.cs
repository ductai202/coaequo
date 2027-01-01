using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;

namespace Coaequo.Api.Endpoints;

internal static class BundleApprovalEndpoints
{
    internal static RouteGroupBuilder MapBundleApprovals(this RouteGroupBuilder api)
    {
        var plans = api.MapGroup("/bundle-plans");
        plans.AddEndpointFilter((context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return next(context); });
        plans.MapPost("/{id:guid}/approval-requests", async (Guid id, BundleApprovalRequestInput input, HttpContext h,
            BundleApprovalService service, CancellationToken ct) =>
            Results.Ok(await service.RequestAsync(h.RequireTenant("Engineer"), id, input, ct)));
        plans.MapPost("/{id:guid}/successors", async (Guid id, BundleSuccessorRequest input, HttpContext h,
            BundlePlanService service, CancellationToken ct) =>
        {
            var (plan, created) = await service.CreateSuccessorAsync(h.RequireTenant("Engineer"), id, input, ct);
            return created ? Results.Created($"/api/v1/bundle-plans/{plan.Id}", plan) : Results.Ok(plan);
        });

        var group = api.MapGroup("/bundle-approvals");
        group.AddEndpointFilter((context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return next(context); });
        group.MapGet("", async (HttpContext h, BundleApprovalService service, Guid? cursor, CancellationToken ct) =>
            WorkspaceEndpoints.Page(await service.ListAsync(h.RequireTenant(), cursor, ct), x => x.Id));
        group.MapGet("/{id:guid}", async (Guid id, HttpContext h, BundleApprovalService service, CancellationToken ct) =>
            Results.Ok(await service.GetAsync(h.RequireTenant(), id, ct)));
        group.MapPost("/{id:guid}/decision", async (Guid id, BundleApprovalDecisionInput input, HttpContext h,
            BundleApprovalService service, CancellationToken ct) =>
            Results.Ok(await service.DecideAsync(h.RequireTenant("Approver"), id, input, ct)));
        group.MapPost("/{id:guid}/renewals", async (Guid id, BundleApprovalRenewInput input, HttpContext h,
            BundleApprovalService service, CancellationToken ct) =>
            Results.Ok(await service.RenewAsync(h.RequireTenant("Engineer"), id, input, ct)));
        return api;
    }
}
