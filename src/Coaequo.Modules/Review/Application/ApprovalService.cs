using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;

namespace Coaequo.Modules.Review.Application;

public sealed record ApprovalView(Guid Id,Guid PlanId,string State,long Version,string ContentHash,
    Guid RequesterId,Guid? ReviewerId,string Reason,string? DecisionReason,DateTime ExpiresAt,
    long Eligible,long Held,long Total,Guid SnapshotId,long MappingVersion,Guid TargetConnectionId,long PolicyVersion,string[] AllowedActions)
{
    public Guid? SupersedesApprovalId {get;init;}
    public long? RemainingPending {get;init;}
    public long? AlreadyApplied {get;init;}
}

internal sealed record ApprovalRow(Guid Id,Guid PlanId,string State,long Version,string ContentHash,
    Guid RequesterId,Guid? ReviewerId,string RequestReason,string? DecisionReason,DateTime ExpiresAt,
    Guid? SupersedesApprovalId,long? RemainingPending,long? AlreadyApplied)
{
    internal bool IsRenewal=>SupersedesApprovalId is not null;

    internal ApprovalView ToView(PlanRow plan,CurrentScope scope)
    {
        return new(Id,PlanId,State,Version,ContentHash,RequesterId,ReviewerId,RequestReason,DecisionReason,ExpiresAt,
            plan.Eligible,plan.Held,plan.Total,plan.SnapshotId,plan.MappingVersion,plan.TargetConnectionId,plan.PolicyVersion,
            State=="Pending" && plan.ApprovalId==Id && plan.State==(IsRenewal?"Paused":"AwaitingApproval")
            && RequesterId!=scope.ActorId && plan.CreatedBy!=scope.ActorId
            && scope.HasRole("Approver") && ExpiresAt>DateTime.UtcNow ? ["approve","reject"] : [])
        {SupersedesApprovalId=SupersedesApprovalId,RemainingPending=RemainingPending,AlreadyApplied=AlreadyApplied};
    }
}

public sealed class ApprovalService(Store store,ITargetOutcomeReader target)
{
    internal const string Columns = """
        id,plan_id AS PlanId,state,version,content_hash AS ContentHash,requester_id AS RequesterId,reviewer_id AS ReviewerId,
        request_reason AS RequestReason,decision_reason AS DecisionReason,expires_at AS ExpiresAt,
        supersedes_approval_id AS SupersedesApprovalId,remaining_pending AS RemainingPending,already_applied AS AlreadyApplied
        """;

    public async Task<ApprovalView> RequestAsync(CurrentScope scope,Guid planId,long expectedVersion,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var tenant=scope.TenantId!.Value;
        PlanRow preview;
        await using(var read=await store.OpenAsync(tenant,ct))
            preview=await PlanQueries.GetAsync(read,planId,ct);
        TargetCapability? capability=null;
        if(preview.State=="Paused" && preview.Version==expectedVersion)
            capability=await target.GetCapabilityAsync(tenant,preview.TargetNamespace,ct);
        await using var tx=await store.OpenAsync(tenant,ct);
        var plan=await PlanQueries.GetAsync(tx,planId,ct,true);
        if (plan.Version!=expectedVersion || plan.ContentHash is null || plan.Eligible<1)
            throw new ScopeException("validated_scope_required",409);
        var renewal=plan.State=="Paused";
        Guid? supersedes=null;
        long? remaining=null,applied=null;
        if(renewal)
        {
            if(capability is null || plan.ApprovalId is not { } prior || !await CanRenewAsync(tx,plan,ct))
                throw new ScopeException("expired_approval_and_settled_remaining_scope_required",409);
            await RequireCurrentInputsAsync(tx,plan,capability,ct);
            supersedes=prior;
            var counts=await CountAsync(tx,plan.Id,ct);
            remaining=counts.Pending;
            applied=counts.Applied;
        }
        else if(plan.State!="Validated" || plan.ApprovalId is not null)
            throw new ScopeException("validated_scope_required",409);

        var approval=Guid.CreateVersion7();
        var inserted=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,state,expires_at,
                 supersedes_approval_id,remaining_pending,already_applied)
            SELECT @tenant,@approval,@planId,@actor,@reason,@ContentHash,'Pending',clock_timestamp()+interval '4 hours',
                 @supersedes,@remaining,@applied
            WHERE access.actor_has_role(@tenant,@actor,'Engineer');
            """,new {tenant,approval,planId,actor=scope.ActorId,reason,plan.ContentHash,supersedes,remaining,applied},ct));
        if(inserted!=1) throw new ScopeException("engineer_role_revoked",403);
        if(renewal)
        {
            var count=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                INSERT INTO review.approval_remaining_item(tenant_id,approval_id,item_id)
                SELECT tenant_id,@approval,id FROM execution.migration_item
                WHERE tenant_id=@tenant AND plan_id=@planId AND state='Pending'
                """,new{tenant,approval,planId},ct));
            if(count!=remaining) throw new ScopeException("approval_scope_changed",409);
        }
        var changed=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan SET state=@state,version=version+1,approval_id=@approval,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@planId AND access.actor_has_role(@tenant,@actor,'Engineer');
            """,new{tenant,planId,approval,actor=scope.ActorId,state=renewal?"Paused":"AwaitingApproval"},ct));
        if(changed!=1) throw new ScopeException("engineer_role_revoked",403);
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,renewal?"approval.renewal_requested":"approval.requested",approval,reason,ct);
        var row=await FindAsync(tx,approval,ct);
        var after=await PlanQueries.GetAsync(tx,planId,ct);
        await tx.CommitAsync(ct);
        return row.ToView(after,scope);
    }

    public async Task<ApprovalView> DecideAsync(CurrentScope scope,Guid id,long expectedVersion,string decision,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Approver");
        if (decision is not ("approve" or "reject")) throw new ScopeException("invalid_decision",400);
        var tenant=scope.TenantId!.Value;
        ApprovalRow initial;
        PlanRow preview;
        await using(var read=await store.OpenAsync(tenant,ct))
        {
            initial=await FindAsync(read,id,ct);
            preview=await PlanQueries.GetAsync(read,initial.PlanId,ct);
        }
        if (scope.ActorId==initial.RequesterId || scope.ActorId==preview.CreatedBy)
            throw new ScopeException("independent_approver_required",403);
        TargetCapability? capability=null;
        if(initial.IsRenewal && decision=="approve" && preview.State=="Paused" && preview.ApprovalId==id)
            capability=await target.GetCapabilityAsync(tenant,preview.TargetNamespace,ct);
        await using var tx=await store.OpenAsync(tenant,ct);
        var plan=await PlanQueries.GetAsync(tx,initial.PlanId,ct,true);
        var row=await FindAsync(tx,id,ct,true);
        if (scope.ActorId==row.RequesterId || scope.ActorId==plan.CreatedBy)
            throw new ScopeException("independent_approver_required",403);
        if (plan.State!=(row.IsRenewal?"Paused":"AwaitingApproval") || plan.ApprovalId!=id || plan.ContentHash!=row.ContentHash ||
            row.State!="Pending" || row.Version!=expectedVersion)
            throw new ScopeException("approval_scope_changed",409);
        if(row.IsRenewal && decision=="approve")
        {
            if(capability is null || !await IsExactRemainingAsync(tx,plan,row,ct))
                throw new ScopeException("approval_scope_changed",409);
            await RequireCurrentInputsAsync(tx,plan,capability,ct);
        }
        var updated=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE review.approval SET state=@state,reviewer_id=@actor,decision_reason=@reason,decided_at=clock_timestamp(),version=version+1
            WHERE tenant_id=@tenant AND id=@id AND expires_at>clock_timestamp()
              AND access.actor_has_role(@tenant,@actor,'Approver')
              AND (NOT @needsEngineer OR access.actor_has_role(@tenant,requester_id,'Engineer'))
            """,new {tenant,id,state=decision=="approve"?"Approved":"Rejected",actor=scope.ActorId,reason,
                needsEngineer=row.IsRenewal && decision=="approve"},ct));
        if (updated!=1) throw new ScopeException("approval_expired_or_role_revoked",409);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan SET state=@state,version=version+1,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@planId
            """,new {tenant,planId=plan.Id,state=row.IsRenewal?"Paused":decision=="approve"?"Approved":"Rejected"},ct));
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,(row.IsRenewal?"approval.renewal_":"approval.")+decision,id,reason,ct);
        var after=await FindAsync(tx,id,ct);
        var updatedPlan=await PlanQueries.GetAsync(tx,plan.Id,ct);
        await tx.CommitAsync(ct);
        return after.ToView(updatedPlan,scope);
    }

    public async Task<ApprovalView> GetAsync(CurrentScope scope,Guid id,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer","Approver","Operator","Auditor");
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        var row=await FindAsync(tx,id,ct);
        return row.ToView(await PlanQueries.GetAsync(tx,row.PlanId,ct),scope);
    }

    public async Task<IReadOnlyList<ApprovalView>> ListAsync(CurrentScope scope,Guid? cursor,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer","Approver","Operator","Auditor");
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        var rows=(await tx.Connection.QueryAsync<ApprovalRow>(PlanQueries.Sql(tx,"SELECT "+Columns+" "+"""
             FROM review.approval WHERE tenant_id=@tenant AND approval_shape=1 AND (@cursor::uuid IS NULL OR id<@cursor)
             ORDER BY id DESC LIMIT 101
             """,new {tenant=tx.TenantId,cursor},ct))).AsList();
        var result=new List<ApprovalView>(rows.Count);
        foreach(var row in rows) result.Add(row.ToView(await PlanQueries.GetAsync(tx,row.PlanId,ct),scope));
        return result;
    }

    internal static async Task<ApprovalRow> FindAsync(ScopedTransaction tx,Guid id,CancellationToken ct,bool takeLock=false) =>
        await tx.Connection.QuerySingleOrDefaultAsync<ApprovalRow>(PlanQueries.Sql(tx,"SELECT "+Columns+" "+"""
             FROM review.approval WHERE tenant_id=@tenant AND id=@id AND approval_shape=1
             """+(takeLock?" FOR UPDATE":""),new {tenant=tx.TenantId,id},ct))
        ?? throw new ScopeException("approval_not_found",404);

    internal static async Task<bool> IsCurrentAsync(ScopedTransaction tx,PlanRow plan,Guid operatorId,CancellationToken ct)
    {
        if (plan.ApprovalId is null || plan.ContentHash is null || operatorId==Guid.Empty) return false;
        return await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM review.approval
                WHERE tenant_id=@tenant AND id=@approval AND plan_id=@plan AND approval_shape=1 AND state='Approved'
                  AND content_hash=@hash AND reviewer_id<>requester_id AND reviewer_id<>@creator
                  AND expires_at>clock_timestamp()
                  AND access.actor_has_role(@tenant,reviewer_id,'Approver')
                  AND access.actor_has_role(@tenant,requester_id,'Engineer')
                  AND access.actor_has_role(@tenant,@operatorId,'Operator'))
            """,new {tenant=tx.TenantId,approval=plan.ApprovalId,plan=plan.Id,hash=plan.ContentHash,creator=plan.CreatedBy,operatorId},ct));
    }

    internal static async Task<bool> CanRenewAsync(ScopedTransaction tx,PlanRow plan,CancellationToken ct)
    {
        if(plan.State!="Paused" || plan.ApprovalId is null || plan.ContentHash is null) return false;
        var expired=await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM review.approval WHERE tenant_id=@tenant AND id=@approval AND plan_id=@plan
               AND approval_shape=1 AND content_hash=@hash AND expires_at<=clock_timestamp()
               AND (state='Approved' OR (state='Pending' AND supersedes_approval_id IS NOT NULL)))
            """,new{tenant=tx.TenantId,approval=plan.ApprovalId,plan=plan.Id,hash=plan.ContentHash},ct));
        if(!expired) return false;
        var counts=await CountAsync(tx,plan.Id,ct);
        return counts.Pending>0 && !counts.Unsettled;
    }

    private sealed record RemainingCounts(long Pending,long Applied,bool Unsettled);
    private static Task<RemainingCounts> CountAsync(ScopedTransaction tx,Guid id,CancellationToken ct)=>
        tx.Connection.QuerySingleAsync<RemainingCounts>(PlanQueries.Sql(tx,"""
          SELECT count(*) FILTER(WHERE i.state='Pending') AS Pending,count(*) FILTER(WHERE i.state='Applied') AS Applied,
            COALESCE(bool_or(i.state IN ('Sending','Unknown') OR e.state IN ('Sending','Unknown')),false)
             OR EXISTS(SELECT 1 FROM execution.target_effect effect JOIN execution.migration_item member
                        ON member.tenant_id=effect.tenant_id AND member.id=effect.item_id
                        WHERE member.tenant_id=@tenant AND member.plan_id=@id AND effect.state IN ('Sending','Unknown')) AS Unsettled
          FROM execution.migration_item i LEFT JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
          WHERE i.tenant_id=@tenant AND i.plan_id=@id
          """,new{tenant=tx.TenantId,id},ct));

    internal static async Task<bool> IsExactRemainingAsync(ScopedTransaction tx,PlanRow plan,ApprovalRow row,CancellationToken ct)
    {
        if(!row.IsRenewal) return true;
        var counts=await CountAsync(tx,plan.Id,ct);
        if(counts.Unsettled || counts.Pending<1 || counts.Pending!=row.RemainingPending || counts.Applied!=row.AlreadyApplied) return false;
        return await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT NOT EXISTS(
              SELECT id FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@plan AND state='Pending'
              EXCEPT SELECT item_id FROM review.approval_remaining_item WHERE tenant_id=@tenant AND approval_id=@id)
            AND NOT EXISTS(
              SELECT item_id FROM review.approval_remaining_item WHERE tenant_id=@tenant AND approval_id=@id
              EXCEPT SELECT id FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@plan AND state='Pending')
            """,new{tenant=tx.TenantId,plan=plan.Id,id=row.Id},ct));
    }

    internal static async Task<bool> CanResumeRemainingAsync(ScopedTransaction tx,PlanRow plan,CancellationToken ct)
    {
        if(plan.ApprovalId is not { } id) return false;
        var row=await FindAsync(tx,id,ct);
        if(!row.IsRenewal) return true;
        // After an explicitly resumed generation, some of its immutable membership can
        // be settled. It can never acquire a new member, and unresolved effects block resume.
        var counts=await CountAsync(tx,plan.Id,ct);
        if(counts.Unsettled || counts.Pending<1) return false;
        return await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
           SELECT NOT EXISTS(
             SELECT i.id FROM execution.migration_item i WHERE i.tenant_id=@tenant AND i.plan_id=@plan AND i.state='Pending'
             EXCEPT SELECT item_id FROM review.approval_remaining_item WHERE tenant_id=@tenant AND approval_id=@id)
           """,new{tenant=tx.TenantId,plan=plan.Id,id},ct));
    }

    internal static Task<bool> IsItemCoveredAsync(ScopedTransaction tx,Guid? approval,Guid item,CancellationToken ct)=>
        tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
           SELECT EXISTS(SELECT 1 FROM review.approval a WHERE a.tenant_id=@tenant AND a.id=@approval AND a.approval_shape=1 AND
              (a.supersedes_approval_id IS NULL OR EXISTS(SELECT 1 FROM review.approval_remaining_item m
                WHERE m.tenant_id=a.tenant_id AND m.approval_id=a.id AND m.item_id=@item)))
           """,new{tenant=tx.TenantId,approval,item},ct));

    private static async Task RequireCurrentInputsAsync(ScopedTransaction tx,PlanRow plan,TargetCapability capability,CancellationToken ct)
    {
        if (!PlanService.Matches(plan,capability) ||
            !await SnapshotReader.IsCurrentSealedAsync(tx,plan.SnapshotId,plan.SnapshotHash,ct) ||
            !await MappingReviewService.IsCurrentPublishedAsync(tx,plan.MappingId,plan.MappingVersion,plan.MappingHash,ct))
            throw new ScopeException("current_approval_and_target_contract_required",409);
    }
}
