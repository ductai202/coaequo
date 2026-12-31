'use strict';
// Local synthetic benchmark-only independent provenance oracle. SQL is strictly
// read-only, bounded to the exact plan and immutable renewal membership. It is
// NOT an application authorization bypass or a substitute for real role API checks.
const {check,Stop,sha}=require('./slice1-e2e.cjs');
const guid=x=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const fields=['employeeNumber','legalName','status','hireDate','sourceVersion'];
function assertRenewalChain(plan,old,current,proof){
  check([plan.id,old.id,current.id].every(guid)&&plan.approvalId===current.id&&current.supersedesApprovalId===old.id&&
    old.supersedesApprovalId===null&&old.state==='Approved'&&current.state==='Approved'&&old.id!==current.id&&
    old.planId===plan.id&&current.planId===plan.id&&old.contentHash===plan.contentHash&&current.contentHash===plan.contentHash&&
    [old.requesterId,old.reviewerId,current.requesterId,current.reviewerId,plan.createdBy].every(guid)&&old.requesterId===plan.createdBy&&current.requesterId===plan.createdBy&&old.requesterId!==old.reviewerId&&current.requesterId!==current.reviewerId&&
    [old,current].every(x=>x.snapshotId===plan.snapshotId&&x.mappingVersion===plan.mappingVersion&&x.targetConnectionId===plan.targetConnectionId&&
      x.eligible===plan.eligible&&x.held===plan.held&&x.total===plan.total)&&old.policyVersion===current.policyVersion&&
    current.alreadyApplied===proof.alreadyApplied&&current.remainingPending===proof.remainingPending&&
    current.alreadyApplied+current.remainingPending===plan.eligible,'trace_renewal_chain_scope_mismatch');
}
function readRenewalScope(localCommand,plan,old,current){
  check([plan.id,old.id,current.id].every(guid),'trace_scope_bad_id');
  const sql=`BEGIN READ ONLY; SET LOCAL statement_timeout='30s';
WITH scoped AS (
 SELECT i.id, i.tenant_id, i.source_row, i.state, i.target_id, i.source_hash, s.content_hash AS sealed_hash,
        e.id AS effect_id, e.approval_id AS effect_approval, e.state AS effect_state,
        a.approval_id AS applied_attempt_approval,
        CASE WHEN m.item_id IS NOT NULL THEN '${current.id}'::uuid ELSE '${old.id}'::uuid END AS required_approval,
        m.item_id IS NOT NULL AS renewed
 FROM execution.migration_plan p
 JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id
 LEFT JOIN sources.source_record s ON s.tenant_id=p.tenant_id AND s.snapshot_id=p.snapshot_id AND s.row_number=i.source_row
 LEFT JOIN review.approval_remaining_item m ON m.tenant_id=p.tenant_id AND m.approval_id='${current.id}' AND m.item_id=i.id
 LEFT JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id AND e.item_id=i.id
 LEFT JOIN LATERAL (SELECT w.approval_id FROM execution.write_attempt w WHERE w.tenant_id=e.tenant_id AND w.effect_id=e.id AND w.state='Applied' ORDER BY w.number DESC LIMIT 1) a ON true
 WHERE p.id='${plan.id}' AND p.approval_id='${current.id}'
), aggregates AS (
 SELECT count(*) AS total, count(*) FILTER (WHERE state='Applied' AND NOT renewed) AS historical_applied,
 count(*) FILTER (WHERE state='Applied' AND renewed) AS renewed_applied,
 count(DISTINCT id) FILTER (WHERE state='Applied') AS distinct_applied_items,
 count(DISTINCT effect_id) FILTER (WHERE state='Applied') AS distinct_applied_effects,
 count(DISTINCT target_id) FILTER (WHERE state='Applied') AS distinct_applied_targets,
 (SELECT count(*) FROM review.approval_remaining_item m JOIN execution.migration_plan p ON p.tenant_id=m.tenant_id WHERE p.id='${plan.id}' AND m.approval_id='${current.id}') AS entire_renewed_membership,
 count(*) FILTER (WHERE renewed) AS renewed_membership,
 count(*) FILTER (WHERE state<>'Applied' AND renewed) AS wrong_membership_state,
 count(*) FILTER (WHERE state='Applied' AND (effect_state IS DISTINCT FROM 'Applied' OR effect_approval IS DISTINCT FROM required_approval OR applied_attempt_approval IS DISTINCT FROM required_approval)) AS wrong_effect_or_attempt_approval,
 count(*) FILTER (WHERE source_hash IS DISTINCT FROM sealed_hash) AS wrong_sealed_source,
 count(*) FILTER (WHERE state<>'Applied' AND effect_id IS NOT NULL) AS nonapplied_effects FROM scoped
), attempts AS (
 SELECT count(*) FILTER (WHERE w.approval_id IS DISTINCT FROM s.required_approval) AS wrong_attempt_approval,
 count(*) AS attempt_count FROM scoped s JOIN execution.write_attempt w ON w.tenant_id=s.tenant_id AND w.effect_id=s.effect_id
), samples AS (
 SELECT source_row,id,target_id,source_hash,required_approval,renewed,row_number() OVER(PARTITION BY renewed ORDER BY source_row) AS ord
 FROM scoped WHERE state='Applied'
)
SELECT json_build_object('summary',(SELECT row_to_json(aggregates) FROM aggregates),'attempts',(SELECT row_to_json(attempts) FROM attempts),
 'rows',(SELECT json_agg(samples ORDER BY renewed,source_row) FROM samples WHERE ord<=70)); ROLLBACK;`;
  const output=localCommand('docker',['compose','--env-file','deploy/.env','-f','deploy/compose.yaml','exec','-T','postgres','psql','-X','-qAt','-v','ON_ERROR_STOP=1','-U','coaequo_migrator','-d','coaequo','-c',sql],40000);
  const q=JSON.parse(output),s=q.summary;
  check(s.total===plan.total&&s.historical_applied===current.alreadyApplied&&s.renewed_applied===current.remainingPending&&s.renewed_membership===current.remainingPending&&s.entire_renewed_membership===current.remainingPending&&s.distinct_applied_items===plan.eligible&&s.distinct_applied_effects===plan.eligible&&s.distinct_applied_targets===plan.eligible&&
    s.wrong_membership_state===0&&s.wrong_effect_or_attempt_approval===0&&s.wrong_sealed_source===0&&s.nonapplied_effects===0&&q.attempts.wrong_attempt_approval===0&&Array.isArray(q.rows),'trace_immutable_membership_or_attempt_scope_mismatch');
  return {summary:{...s,...q.attempts,method:'local exact-plan PostgreSQL READ ONLY; immutable remaining membership, sealed source hash and per-effect/attempt approval'},rows:q.rows};
}
function chooseGenerationSamples(rows,truthByRow,items){
  const picked=[];
  for(const renewal of [false,true]){
    const statuses=new Set();let count=0;
    for(const row of rows.filter(x=>x.renewed===renewal)){
      const truth=truthByRow.get(row.source_row);
      if(!truth||truth.state!=='Applied'||!/^[a-zA-Z0-9 -]+$/.test(truth.fields.legalName))continue;
      if(statuses.has(truth.fields.status)&&count>=5)continue;
      const item=items?items.get(row.source_row):{id:row.id,sourceRow:row.source_row,targetId:row.target_id,state:'Applied'};
      check(item?.state==='Applied'&&item.id===row.id&&item.targetId===row.target_id,'trace_sample_item_binding_mismatch');
      picked.push({item,truth,approvalId:row.required_approval,sourceHash:row.source_hash,renewal});count++;statuses.add(truth.fields.status);
      if(count>=5&&statuses.size===3)break;
    }
    check(count>=5&&statuses.size===3,'trace_generation_sample_coverage');
  }
  return picked;
}
function fieldChecks(trace,plan,item,truth,field,approvalId,sourceHash){
  return {sourceRow:trace.sourceRow===item.sourceRow,plan:trace.planId===plan.id,snapshot:trace.snapshotId===plan.snapshotId,
    mapping:trace.mappingId===plan.mappingId&&trace.mappingVersion===plan.mappingVersion,
    target:trace.targetConnectionId===plan.targetConnectionId&&trace.targetId===item.targetId&&trace.fieldId===field,
    attemptState:trace.attemptState==='Applied',sourceHash:/^[0-9a-f]{64}$/.test(trace.sourceHash)&&(!sourceHash||trace.sourceHash===sourceHash),
    approval:trace.approvalId===approvalId,valueHash:trace.expectedHash===sha(Buffer.from(JSON.stringify(truth.fields[field])))};
}
async function verifySamples(samples,plan,fetchTrace){
  check(samples.length>0,'no_trace_sample');const generations={};let total=0;const details=[];
  for(const {item,truth,approvalId,sourceHash,renewal} of samples){
    const name=renewal===undefined?'initial':renewal?'renewed':'historical';generations[name]??={records:0,fields:0,approvalId};
    check(generations[name].approvalId===approvalId,'trace_generation_approval_mismatch');generations[name].records++;
    for(const field of fields){
      const trace=await fetchTrace(item,field),checks=fieldChecks(trace,plan,item,truth,field,approvalId,sourceHash);
      const failed=Object.keys(checks).filter(k=>!checks[k]);
      if(failed.length)throw new Stop('trace_mismatch_'+name+'_row_'+item.sourceRow+'_field_'+field+'_'+failed.join('_'));
      details.push({row:item.sourceRow,field,generation:name,approvalId,sourceHash:trace.sourceHash,expectedHash:trace.expectedHash});
      total++;generations[name].fields++;
    }
  }
  return {sampleRecords:samples.length,checkedFields:total,generations,details,method:'independent CSV JSON hashes, exact plan/snapshot/mapping/target, actual attempt approval and sealed source membership'};
}
module.exports={assertRenewalChain,readRenewalScope,chooseGenerationSamples,fieldChecks,verifySamples};
