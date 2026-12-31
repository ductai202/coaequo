using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using Coaequo.Modules.Review.Application;

namespace Coaequo.Modules.Execution.Application;

public sealed record PlanCreate(Guid SnapshotId,Guid MappingId,long MappingVersion,Guid TargetConnectionId);
public sealed record PlanView(Guid Id,Guid SnapshotId,Guid MappingId,long MappingVersion,Guid TargetConnectionId,
    Guid? ParentPlanId,Guid CreatedBy,string State,long Version,string? ContentHash,long Total,long Eligible,
    long Held,long Unchanged,long Duplicate,long Rejected,Guid? ApprovalId,DateTime CreatedAt,string[] AllowedActions);

internal sealed record PlanRow(Guid Id,Guid SnapshotId,Guid MappingId,long MappingVersion,Guid TargetConnectionId,
    Guid? ParentPlanId,Guid CreatedBy,string TargetNamespace,Guid NamespaceId,string TargetContract,
    bool TargetAtomic,bool TargetKeyed,int TargetRetentionSeconds,string SnapshotHash,string MappingHash,
    long PolicyVersion,string State,long Version,string? ContentHash,Guid? ApprovalId,Guid? StartedBy,
    long Total,long Eligible,long Held,long Unchanged,long Duplicate,long Rejected,DateTime CreatedAt)
{
    internal PlanView ToView(CurrentScope scope)
    {
        List<string> actions=[];
        if (scope.HasRole("Engineer") && State is "Draft" or "Validating") actions.Add("validate");
        if (scope.HasRole("Engineer") && State=="Validated" && Eligible>0) actions.Add("approval-requests");
        if (scope.HasRole("Operator"))
        {
            if (State=="Approved") actions.Add("start");
            if (State is "NeedsReconciliation" or "Cancelled" or "Completed") actions.Add("reconcile");
            if (State is "Scheduled" or "Running") actions.Add("pause");

            if (State is "Scheduled" or "Running" or "Paused" or "Parked" or "Approved") actions.Add("cancel");
        }

        if (scope.HasRole("Engineer") && State is "NeedsReconciliation" or "Cancelled" or "Completed") actions.Add("child-plans");
        return new(Id,SnapshotId,MappingId,MappingVersion,TargetConnectionId,ParentPlanId,CreatedBy,State,
            Version,ContentHash,Total,Eligible,Held,Unchanged,Duplicate,Rejected,ApprovalId,CreatedAt,[..actions]);
    }
}

internal static class PlanQueries
{
    internal const string Columns = """
        id,snapshot_id AS SnapshotId,mapping_id AS MappingId,mapping_version AS MappingVersion,
        target_connection_id AS TargetConnectionId,parent_plan_id AS ParentPlanId,created_by AS CreatedBy,
        target_namespace AS TargetNamespace,namespace_id AS NamespaceId,target_contract AS TargetContract,
        target_atomic AS TargetAtomic,target_keyed AS TargetKeyed,target_retention_seconds AS TargetRetentionSeconds,
        snapshot_hash AS SnapshotHash,mapping_hash AS MappingHash,policy_version AS PolicyVersion,
        state,version,content_hash AS ContentHash,approval_id AS ApprovalId,started_by AS StartedBy,
        total,eligible,held,unchanged,duplicate,rejected,created_at AS CreatedAt
        """;

    internal static CommandDefinition Sql(ScopedTransaction tx,string sql,object? args,CancellationToken ct) =>
        new(sql,args,tx.Transaction,cancellationToken:ct);

    internal static async Task<PlanRow> GetAsync(ScopedTransaction tx,Guid id,CancellationToken ct,bool takeLock=false)
    {
        return await tx.Connection.QuerySingleOrDefaultAsync<PlanRow>(Sql(tx,
            "SELECT "+Columns+" FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@id AND plan_shape=1"+
            (takeLock?" FOR UPDATE":""), new { tenant=tx.TenantId,id },ct))
            ?? throw new ScopeException("plan_not_found",404);
    }

    internal static async Task<PlanView> ViewAsync(ScopedTransaction tx,PlanRow plan,CurrentScope scope,CancellationToken ct)
    {
        var view=plan.ToView(scope);
        if(plan.State is not ("Paused" or "Parked")) return view;
        var actions=view.AllowedActions.ToList();
        if(scope.HasRole("Engineer") && await ApprovalService.CanRenewAsync(tx,plan,ct)) actions.Add("approval-requests");
        if(scope.HasRole("Operator") && await ApprovalService.IsCurrentAsync(tx,plan,scope.ActorId,ct) &&
           await ApprovalService.CanResumeRemainingAsync(tx,plan,ct)) actions.Add("resume");
        return view with {AllowedActions=[..actions]};
    }

    internal static async Task AssertTenantActiveAsync(ScopedTransaction tx,CancellationToken ct)
    {
        if (!await tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,
            "SELECT EXISTS (SELECT 1 FROM access.tenant WHERE id=@tenant AND status='Active')",
            new { tenant=tx.TenantId },ct)))
        {
            throw new ScopeException("tenant_inactive",403);
        }
    }
}
