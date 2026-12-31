using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Review.Application;

namespace Coaequo.Api.Endpoints;

internal static class PlanEndpoints
{
    internal static RouteGroupBuilder MapPlans(this RouteGroupBuilder api)
    {
        api.MapGet("/plans",async (HttpContext h,PlanService service,Guid? cursor,CancellationToken ct) =>
            WorkspaceEndpoints.Page(await service.ListAsync(h.RequireTenant(),cursor,ct),x=>x.Id));
        api.MapGet("/plans/{id:guid}",async (Guid id,HttpContext h,PlanService service,CancellationToken ct) =>
            Results.Ok(await service.GetAsync(h.RequireTenant(),id,ct)));
        api.MapPost("/plans",async (PlanCreate input,HttpContext h,PlanService service,CancellationToken ct) =>
            Results.Ok(await service.CreateAsync(h.RequireTenant("Engineer"),input,ct)));
        api.MapPost("/plans/{id:guid}/validate",async (Guid id,Version input,HttpContext h,PlanService service,CancellationToken ct) =>
            Results.Ok(await service.ValidateAsync(h.RequireTenant("Engineer"),id,input.ExpectedVersion,ct)));
        api.MapPost("/plans/{id:guid}/approval-requests",async (
            Guid id,ActionInput input,HttpContext h,ApprovalService service,CancellationToken ct) =>
            Results.Ok(await service.RequestAsync(h.RequireTenant("Engineer"),id,input.ExpectedVersion,WorkspaceEndpoints.CheckReason(input.Reason),ct)));
        api.MapGet("/approvals",async (HttpContext h,ApprovalService service,Guid? cursor,CancellationToken ct) =>
            WorkspaceEndpoints.Page(await service.ListAsync(h.RequireTenant(),cursor,ct),x=>x.Id));
        api.MapGet("/approvals/{id:guid}",async (Guid id,HttpContext h,ApprovalService service,CancellationToken ct) =>
            Results.Ok(await service.GetAsync(h.RequireTenant(),id,ct)));
        api.MapPost("/approvals/{id:guid}/decision",async (
            Guid id,DecisionInput input,HttpContext h,ApprovalService service,CancellationToken ct) =>
            Results.Ok(await service.DecideAsync(h.RequireTenant("Approver"),id,input.ExpectedVersion,input.Decision,WorkspaceEndpoints.CheckReason(input.Reason),ct)));
        api.MapGet("/plans/{id:guid}/run",async (Guid id,HttpContext h,PlanControlService service,long? cursor,CancellationToken ct) =>
            Results.Ok(await service.GetRunAsync(h.RequireTenant(),id,cursor??0,ct)));
        api.MapPost("/plans/{id:guid}/{action:regex(^(start|pause|resume|cancel)$)}",async (
            Guid id,string action,ActionInput input,HttpContext h,PlanControlService service,CancellationToken ct) =>
            Results.Ok(await service.ChangeAsync(h.RequireTenant("Operator"),id,action,input.ExpectedVersion,
                WorkspaceEndpoints.CheckReason(input.Reason),ct)));
        return api;
    }

    internal sealed record Version(long ExpectedVersion);
    internal sealed record ActionInput(long ExpectedVersion,string Reason);
    internal sealed record DecisionInput(long ExpectedVersion,string Decision,string Reason);
}
