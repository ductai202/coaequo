using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;

namespace Coaequo.Api.Endpoints;

internal static class ConflictEndpoints
{
    internal static RouteGroupBuilder MapConflicts(this RouteGroupBuilder api)
    {
        api.MapGet("/conflicts",async (HttpContext h,ConflictCaseService service,string? kind,string? state,Guid? cursor,CancellationToken ct)=>
        {
            h.Response.Headers.CacheControl="no-store";
            return WorkspaceEndpoints.Page(await service.ListAsync(h.RequireTenant("Engineer","Steward","Auditor"),kind,state,cursor,ct),x=>x.Id);
        });
        api.MapGet("/cases/{id:guid}",async (Guid id,HttpContext h,ConflictCaseService service,CancellationToken ct)=>
        {
            h.Response.Headers.CacheControl="no-store";
            return Results.Ok(await service.GetAsync(h.RequireTenant("Engineer","Steward","Auditor"),id,ct));
        });
        api.MapPost("/cases/{id:guid}/decisions",async (Guid id,ConflictDecisionInput input,HttpContext h,ConflictCaseService service,CancellationToken ct)=>
        {
            h.Response.Headers.CacheControl="no-store";
            return Results.Ok(await service.DecideAsync(h.RequireTenant("Steward"),id,input,ct));
        });
        return api;
    }
}
