using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Reconciliation.Application;

public sealed record ReconciliationItem(Guid ItemId,long SourceRow,string? TargetId,string State,string Reason);
public sealed record ReconciliationView(Guid PlanId,Guid? RunId,string State,
    long Matched,long Missing,long Changed,long Duplicates,long Unknown,long Held,long Total,
    long Deduplicated,long Rejected,IReadOnlyList<ReconciliationItem> Items,long? NextCursor);
public sealed record ValueTrace(Guid TargetConnectionId,string TargetId,string FieldId,Guid PlanId,Guid SnapshotId,
    Guid MappingId,long MappingVersion,long SourceRow,string SourceHash,Guid? ApprovalId,string AttemptState,string ExpectedHash);

public sealed class ReconciliationService(Store store,ITargetOutcomeReader reader)
{
    public async Task<ReconciliationView> ReconcileAsync(CurrentScope scope,Guid planId,long expectedVersion,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Operator");
        var tenant=scope.TenantId!.Value;
        var run=Guid.CreateVersion7();
        PlanRow plan;
        await using (var tx=await store.OpenAsync(tenant,ct))
        {
            plan=await PlanQueries.GetAsync(tx,planId,ct,true);
            await DemandCurrentOperatorAsync(tx,scope.ActorId,ct);
            if (plan.Version!=expectedVersion || plan.State is not ("NeedsReconciliation" or "Cancelled" or "Completed") || plan.ContentHash is null)
            {
                throw new ScopeException("plan_not_ready_for_reconciliation",409);
            }
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE reconciliation.reconciliation_run SET state='Failed',completed_at=clock_timestamp()
                WHERE tenant_id=@tenant AND plan_id=@planId AND state='Running' AND created_at<clock_timestamp()-interval '2 hours'
                """,new {tenant,planId},ct));
            var count=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                INSERT INTO reconciliation.reconciliation_run(tenant_id,id,plan_id,actor_id,state,plan_version)
                VALUES (@tenant,@run,@planId,@actor,'Running',@expectedVersion) ON CONFLICT DO NOTHING
                """,new {tenant,run,planId,actor=scope.ActorId,expectedVersion},ct));
            if (count!=1) throw new ScopeException("reconciliation_in_progress",409);
            await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"reconciliation.started",run,reason,ct);
            await tx.CommitAsync(ct);
        }

        try
        {
            var cap=await reader.GetCapabilityAsync(tenant,plan.TargetNamespace,ct);
            if (!PlanService.Matches(plan,cap)) throw new ScopeException("target_contract_changed",409);
            var totals=new long[7];
            var proofService=new UncertainEffectProbe(store,reader);
            long after=0;
            while(true)
            {
                Row[] rows;
                await using(var tx=await store.OpenAsync(tenant,ct))
                {
                    await DemandCurrentOperatorAsync(tx,scope.ActorId,ct);
                    rows=(await tx.Connection.QueryAsync<Row>(PlanQueries.Sql(tx,"""
                       SELECT id,source_row AS SourceRow,state,identity,payload,payload_digest AS Digest,
                              target_id AS TargetId,target_version AS TargetVersion
                       FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@planId AND source_row>@after
                       ORDER BY source_row LIMIT 500
                       """,new {tenant,planId,after},ct))).ToArray();
                }
                if (rows.Length==0) break;

                var observed=new Observation[rows.Length];
                await Parallel.ForEachAsync(Enumerable.Range(0,rows.Length),
                    new ParallelOptions { MaxDegreeOfParallelism=8,CancellationToken=ct },async (i,token)=>
                    {
                        var row=rows[i];
                        TargetLookup? outcome=null;
                        if (row.State=="Unknown")
                        {
                            var observation=await proofService.ReadAndRecordAsync(tenant,planId,row.Id,scope.ActorId,token);
                            if (!observation.ExactEffectRecorded || observation.Lookup?.Records.SingleOrDefault() is not { } receipt)
                            {
                                observed[i]=new Observation(row.Id,row.SourceRow,row.TargetId,"Unknown",observation.Evidence);
                                return;
                            }
                            row=row with {State="Applied",TargetId=receipt.TargetId,TargetVersion=receipt.TargetVersion};
                            outcome=observation.Lookup;
                        }
                        if (outcome is null && row.Identity is { } identity && row.State is "Applied" or "Unchanged")
                        {
                            try { outcome=await reader.LookupAsync(tenant,plan.TargetNamespace,plan.NamespaceId,identity,token); }
                            catch (TargetUnavailableException) { }
                        }
                        var (state,code)=ReconciliationOracle.Compare(row.State,row.Payload,row.Digest,row.TargetId,row.TargetVersion,outcome);
                        observed[i]=new Observation(row.Id,row.SourceRow,row.TargetId,state,code);
                    });
                foreach(var observation in observed)
                {
                    totals[observation.State switch
                    {
                        "Matched"=>0,"Missing"=>1,"Changed"=>2,"Duplicate"=>3,"Unknown"=>4,"Held"=>5,"Deduplicated"=>6,
                        _=>throw new InvalidOperationException("Unaccounted reconciliation state.")
                    }]++;
                }

                await AddObservationsAsync(tenant,run,observed.Where(row=>row.State is not ("Matched" or "Deduplicated")).ToArray(),ct);
                after=rows[^1].SourceRow;
            }
            if (totals.Sum()!=plan.Total) throw new ScopeException("reconciliation_unaccounted_items",409);
            await using var finish=await store.OpenAsync(tenant,ct);
            var current=await PlanQueries.GetAsync(finish,planId,ct,true);
            await DemandCurrentOperatorAsync(finish,scope.ActorId,ct);
            if (current.Version!=expectedVersion) throw new ScopeException("reconciliation_scope_changed",409);
            await finish.Connection.ExecuteAsync(PlanQueries.Sql(finish,"""
                UPDATE reconciliation.reconciliation_run SET state='Finished',total=@total,matched=@matched,missing=@missing,
                    changed=@changed,duplicates=@duplicates,unknown=@unknown,held=@held,completed_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@run AND state='Running'
                """,new {tenant,run,total=plan.Total,matched=totals[0],missing=totals[1],changed=totals[2],
                    duplicates=totals[3],unknown=totals[4],held=totals[5]},ct));
            if (current.State=="NeedsReconciliation" && totals.Skip(1).Take(5).All(x=>x==0) && plan.Rejected==0)
            {
                await finish.Connection.ExecuteAsync(PlanQueries.Sql(finish,"""
                    UPDATE execution.migration_plan SET state='Completed',version=version+1,updated_at=clock_timestamp()
                    WHERE tenant_id=@tenant AND id=@planId
                    """,new {tenant,planId},ct));
            }
            await AuditWriter.AppendAsync(finish,tenant,scope.ActorId,"reconciliation.finished",run,null,ct);
            await finish.CommitAsync(ct);
            return await GetAsync(scope,planId,0,ct);
        }
        catch
        {
            await MarkFailedAsync(tenant,run);
            throw;
        }
    }

    private static async Task DemandCurrentOperatorAsync(ScopedTransaction tx,Guid actor,CancellationToken ct)
    {
        if (!await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,
            "SELECT access.actor_has_role(@tenant,@actor,'Operator')",new {tenant=tx.TenantId,actor},ct)))
        {
            throw new ScopeException("operator_role_revoked",403);
        }
    }

    private async Task MarkFailedAsync(Guid tenant,Guid run)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await using var tx=await store.OpenAsync(tenant,timeout.Token);
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE reconciliation.reconciliation_run SET state='Failed',completed_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@run AND state='Running'
                """,new {tenant,run},timeout.Token));
            await tx.CommitAsync(timeout.Token);
        }
        catch(Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException) { }
    }

    private async Task AddObservationsAsync(Guid tenant,Guid run,Observation[] observations,CancellationToken ct)
    {
        if (observations.Length==0) return;
        await using var tx=await store.OpenAsync(tenant,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO reconciliation.mismatch(tenant_id,run_id,source_row,item_id,target_id,state,reason)
            SELECT @tenant,@run,o.row,o.id,o.target,o.state,o.reason
            FROM unnest(@rows::bigint[],@ids::uuid[],@targets::text[],@states::text[],@reasons::text[])
              AS o(row,id,target,state,reason)
            """,new {tenant,run,rows=observations.Select(x=>x.SourceRow).ToArray(),
                ids=observations.Select(x=>x.ItemId).ToArray(),targets=observations.Select(x=>x.TargetId).ToArray(),
                states=observations.Select(x=>x.State).ToArray(),reasons=observations.Select(x=>x.Reason).ToArray()},ct));
        await tx.CommitAsync(ct);
    }

    public async Task<ReconciliationView> GetAsync(CurrentScope scope,Guid planId,long cursor,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer","Operator","Approver","Auditor");
        var tenant=scope.TenantId!.Value;
        await using var tx=await store.OpenAsync(tenant,ct);
        var plan=await PlanQueries.GetAsync(tx,planId,ct);
        var report=await tx.Connection.QueryFirstOrDefaultAsync<ReportRow>(PlanQueries.Sql(tx,"""
            SELECT id,state,total,matched,missing,changed,duplicates,unknown,held
            FROM reconciliation.reconciliation_run WHERE tenant_id=@tenant AND plan_id=@planId ORDER BY id DESC LIMIT 1
            """,new {tenant,planId},ct));
        if (report is null || report.State!="Finished")
        {
            return new(planId,report?.Id,report?.State??"NotRun",0,0,0,0,0,0,0,0,plan.Rejected,[],null);
        }

        var rows=(await tx.Connection.QueryAsync<ReconciliationItem>(PlanQueries.Sql(tx,"""
            SELECT item_id AS ItemId,source_row AS SourceRow,target_id AS TargetId,state,reason
            FROM reconciliation.mismatch WHERE tenant_id=@tenant AND run_id=@run AND source_row>@cursor
            ORDER BY source_row LIMIT 101
            """,new {tenant,run=report.Id,cursor},ct))).AsList();
        return new(planId,report.Id,report.State,report.Matched,report.Missing,report.Changed,report.Duplicates,report.Unknown,
            report.Held,report.Total,report.Total-report.Matched-report.Missing-report.Changed-report.Duplicates-report.Unknown-report.Held,
            plan.Rejected,rows.Take(100).ToArray(),rows.Count>100?rows[99].SourceRow:null);
    }

    public async Task<ValueTrace> TraceAsync(CurrentScope scope,Guid targetConnectionId,string targetId,string fieldId,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Auditor","Operator");
        if (targetId.Length is <1 or >128 || fieldId is not ("employeeNumber" or "legalName" or "status" or "hireDate" or "sourceVersion"))
            throw new ScopeException("trace_not_found",404);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        var row=await tx.Connection.QueryFirstOrDefaultAsync<TraceRow>(PlanQueries.Sql(tx,"""
          SELECT p.id AS PlanId,p.snapshot_id AS SnapshotId,p.mapping_id AS MappingId,p.mapping_version AS MappingVersion,
                 i.source_row AS SourceRow,i.source_hash AS SourceHash,(SELECT a.approval_id FROM execution.write_attempt a WHERE a.tenant_id=i.tenant_id AND a.effect_id=i.effect_id AND a.state='Applied' ORDER BY a.number DESC LIMIT 1) AS ApprovalId,
                 COALESCE(e.state,i.state) AS AttemptState,i.payload
          FROM execution.migration_plan p
          JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id
          LEFT JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
          WHERE p.tenant_id=@tenant AND p.target_connection_id=@targetConnectionId AND i.target_id=@targetId AND i.state IN ('Applied','Unchanged')
          ORDER BY p.created_at DESC,i.source_row LIMIT 1
          """,new {tenant=tx.TenantId,targetConnectionId,targetId},ct));
        if (row is null) throw new ScopeException("trace_not_found",404);
        using var payload=JsonDocument.Parse(row.Payload);
        if (!payload.RootElement.TryGetProperty(fieldId,out var value)) throw new ScopeException("trace_not_found",404);
        return new(targetConnectionId,targetId,fieldId,row.PlanId,row.SnapshotId,row.MappingId,row.MappingVersion,
            row.SourceRow,row.SourceHash,row.ApprovalId,row.AttemptState,ExecutionSafety.Digest(value.GetRawText()));
    }

    private sealed record Row(Guid Id,long SourceRow,string State,string? Identity,byte[]? Payload,string? Digest,string? TargetId,long? TargetVersion);
    private sealed record Observation(Guid ItemId,long SourceRow,string? TargetId,string State,string Reason);
    private sealed record ReportRow(Guid Id,string State,long Total,long Matched,long Missing,long Changed,long Duplicates,long Unknown,long Held);
    private sealed record TraceRow(Guid PlanId,Guid SnapshotId,Guid MappingId,long MappingVersion,long SourceRow,string SourceHash,
        Guid? ApprovalId,string AttemptState,byte[] Payload);
}
