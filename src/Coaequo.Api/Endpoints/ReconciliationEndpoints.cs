using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Reconciliation.Application;

namespace Coaequo.Api.Endpoints;

internal static class ReconciliationEndpoints
{
    internal static RouteGroupBuilder MapReconciliation(this RouteGroupBuilder api)
    {
        api.MapGet("/plans/{id:guid}/reconciliation",async (Guid id,long? cursor,
            HttpContext h,ReconciliationService service,CancellationToken ct) =>
            Results.Ok(await service.GetAsync(h.RequireTenant(),id,cursor??0,ct)));
        api.MapPost("/plans/{id:guid}/reconciliation",async (
            Guid id,PlanEndpoints.ActionInput input,HttpContext h,ReconciliationService service,CancellationToken ct) =>
            Results.Ok(await service.ReconcileAsync(h.RequireTenant("Operator"),id,input.ExpectedVersion,
                WorkspaceEndpoints.CheckReason(input.Reason),ct)));
        api.MapGet("/trace/{targetConnectionId:guid}/{targetId}/{fieldId}",async (Guid targetConnectionId,string targetId,string fieldId,
            HttpContext h,ReconciliationService service,CancellationToken ct) =>
            Results.Ok(await service.TraceAsync(h.RequireTenant(),targetConnectionId,targetId,fieldId,ct)));
        api.MapPost("/plans/{id:guid}/child-plans",async (Guid id,ChildInput input,
            HttpContext h,PlanService service,CancellationToken ct) =>
            Results.Ok(await service.CreateChildAsync(h.RequireTenant("Engineer"),id,input.ExpectedVersion,input.ItemIds,
                WorkspaceEndpoints.CheckReason(input.Reason),ct)));
        return api;
    }

    internal sealed record ChildInput(long ExpectedVersion,Guid[] ItemIds,string Reason);
}
