using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;

namespace Coaequo.Api.Endpoints;

internal static class BundlePlanEndpoints
{
    internal static RouteGroupBuilder MapBundlePlans(this RouteGroupBuilder api)
    {
        var group=api.MapGroup("/bundle-plans");
        group.AddEndpointFilter((context,next)=>{context.HttpContext.Response.Headers.CacheControl="no-store";return next(context);});
        group.MapGet("",async (HttpContext h,BundlePlanService service,Guid? cursor,CancellationToken ct)=>
            WorkspaceEndpoints.Page(await service.ListAsync(h.RequireTenant(),cursor,ct),x=>x.Id));
        group.MapPost("",async (HttpContext h,BundlePlanService service,BundleCreate input,CancellationToken ct)=>
        {
            h.Response.Headers.CacheControl="no-store";
            try {var detail=await service.CreateAsync(h.RequireTenant("Engineer"),input,ct);
                return Results.Created($"/api/v1/bundle-plans/{detail.Id}",detail);}
            catch(BundleCapException ex){return Cap(ex);}
        });
        group.MapGet("/{id:guid}",async (HttpContext h,BundlePlanService service,Guid id,CancellationToken ct)=>
            Results.Ok(await service.GetAsync(h.RequireTenant(),id,ct)));
        group.MapPost("/{id:guid}/validate",async (HttpContext h,BundlePlanService service,Guid id,BundleValidate input,CancellationToken ct)=>
        {
            h.Response.Headers.CacheControl="no-store";
            try{return Results.Ok(await service.ValidateAsync(h.RequireTenant("Engineer"),id,input.ExpectedVersion,ct));}
            catch(BundleCapException ex){return Cap(ex);}
        });
        group.MapGet("/{id:guid}/items",async (HttpContext h,BundlePlanService service,Guid id,string? kind,string? state,Guid? cursor,CancellationToken ct)=>
            WorkspaceEndpoints.Page(await service.ItemsAsync(h.RequireTenant(),id,kind,state,cursor,ct),x=>x.Id));
        group.MapGet("/{id:guid}/dependencies",async (HttpContext h,BundlePlanService service,Guid id,Guid? cursor,CancellationToken ct)=>
            WorkspaceEndpoints.Page(await service.DependenciesAsync(h.RequireTenant(),id,cursor,ct),x=>x.Id));
        return api;
    }
    private static IResult Cap(BundleCapException e)=>Results.Problem(statusCode:429,extensions:new Dictionary<string,object?>
    {
        ["code"]=e.Message,["memberCount"]=e.MemberCount,["rowCount"]=e.RowCount,["byteCount"]=e.ByteCount,
        ["maxMembers"]=BundleCapException.MaxMembers,["maxRows"]=BundleCapException.MaxRows,["maxBytes"]=BundleCapException.MaxBytes
    });
}
