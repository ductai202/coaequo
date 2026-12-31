using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Platform.Application;

namespace Coaequo.Api.Endpoints;

internal static class PlatformEndpoints
{
    internal static RouteGroupBuilder MapPlatform(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/platform");
        group.MapGet("/audit", async (HttpContext context,PlatformService service,Guid? cursor,CancellationToken ct) =>
        {
            context.RequirePlatform();
            return WorkspaceEndpoints.Page(await service.AuditAsync(cursor,ct),x=>x.Id);
        });
        group.MapGet("/jobs", async (HttpContext context,PlatformService service,Guid? cursor,CancellationToken ct) =>
        {
            context.RequirePlatform();
            return WorkspaceEndpoints.Page(await service.JobsAsync(cursor,ct),x=>x.Id);
        });
        group.MapPost("/jobs/{id:guid}/park",async (Guid id,ParkInput input,HttpContext h,PlatformService service,CancellationToken ct) =>
        {
            var scope=h.RequirePlatform();
            SessionEndpoints.RequireRecentLogin(h);
            var version=await service.ParkAsync(id,scope.ActorId,input.ExpectedVersion,WorkspaceEndpoints.CheckReason(input.Reason),ct);
            return Results.Ok(new {id,version,status="Parked"});
        });
        group.MapGet("/{kind:regex(^(tenants|accounts)$)}", async (
            string kind,HttpContext context,PlatformService service,Guid? cursor,CancellationToken ct) =>
        {
            context.RequirePlatform();
            return WorkspaceEndpoints.Page(await service.ListAsync(kind,cursor,ct),x=>x.Id);
        });
        group.MapPost("/{kind:regex(^(tenants|accounts)$)}/{id:guid}/status", async (
            string kind,Guid id,StatusChange input,HttpContext context,PlatformService service,CancellationToken ct) =>
        {
            var scope = context.RequirePlatform();
            SessionEndpoints.RequireRecentLogin(context);
            var version = await service.ChangeStatusAsync(kind=="tenants"?"tenant":"account",id,
                scope.ActorId,input.ExpectedVersion,input.Status,WorkspaceEndpoints.CheckReason(input.Reason),ct);
            return Results.Ok(new { id,version,status=input.Status });
        });
        return api;
    }

    internal sealed record ParkInput(long ExpectedVersion,string Reason);
    internal sealed record StatusChange(long ExpectedVersion,string Status,string Reason);
}
