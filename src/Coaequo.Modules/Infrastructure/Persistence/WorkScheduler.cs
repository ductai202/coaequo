using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Sources.Application;
using Dapper;
using Microsoft.Extensions.DependencyInjection;

namespace Coaequo.Modules.Infrastructure.Persistence;

public interface IWorkScheduler
{
    Task<bool> RunOneAsync(CancellationToken ct);
}

internal sealed class WorkScheduler(Store store,IServiceScopeFactory scopes) : IWorkScheduler
{
    private WorkHint? after;
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        WorkHint[] hints;
        await using (var sql=await store.Discovery.OpenConnectionAsync(ct))
        {
            const string scan="""
                SELECT tenant_id AS TenantId,kind FROM execution.work_discovery
                WHERE oldest_ready<=clock_timestamp()
                  AND (@tenant::uuid IS NULL OR (tenant_id,kind)>(@tenant::uuid,@kind::text))
                ORDER BY tenant_id,kind LIMIT 128
                """;
            hints=(await sql.QueryAsync<WorkHint>(new CommandDefinition(scan,
                new {tenant=after?.TenantId,kind=after?.Kind??""},cancellationToken:ct))).ToArray();
            if (hints.Length==0 && after is not null)
            {
                after=null;
                hints=(await sql.QueryAsync<WorkHint>(new CommandDefinition(scan,
                    new {tenant=(Guid?)null,kind=""},cancellationToken:ct))).ToArray();
            }
        }
        if (hints.Length==0) return false;
        await using var scope=scopes.CreateAsyncScope();
        for(var i=0;i<Math.Min(16,hints.Length);i++)
        {
            var hint=hints[i];
            after=hint;
            var progress=hint.Kind switch
            {
                "import" => await scope.ServiceProvider.GetRequiredService<ImportJobHandler>().ProcessOneAsync(hint.TenantId,ct),
                "execute" => await scope.ServiceProvider.GetRequiredService<ExecutionDispatcher>().ProcessOneAsync(hint.TenantId,ct),
                _=>false
            };
            if (progress) return true;
        }
        return false;
    }

    private sealed record WorkHint(Guid TenantId,string Kind);
}
