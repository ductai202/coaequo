'use strict';
// Read-only followup for the exact terminal synthetic report; never requests
// approval, starts/resumes work, reimports, or invokes POST reconciliation.
const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {root,sha,check,Stop,oracle,localCommand,readCredentials,auth,request}=require('./slice1-e2e.cjs');
const proof=require('./trace-proof.cjs');
async function main(){
  const args=process.argv.slice(2);check(args.length===4&&args[0]==='--terminal-report'&&args[2]==='--expected-plan-hash','explicit_terminal_report_and_hash_required');
  const source=fs.realpathSync(path.resolve(root,args[1])),baseDir=fs.realpathSync(path.join(root,'artifacts','benchmarks'));
  check(path.relative(baseDir,source)&&!path.relative(baseDir,source).startsWith('..')&&path.basename(source)==='report.json','terminal_local_report_required');
  const priorBytes=fs.readFileSync(source),prior=JSON.parse(priorBytes);
  check(prior.rows===100000&&prior.stage==='independentTraceSample'&&prior.error==='trace_independent_expected_value_mismatch'&&prior.status==='INCOMPLETE_OR_FAILED'&&
    prior.validation?.contentHash===args[3]&&prior.approvalEvidence?.renewedApproval&&prior.run?.state==='NeedsReconciliation'&&prior.run.counts.pending===0&&prior.run.counts.sending===0&&prior.run.counts.unknown===0&&prior.run.counts.rejected===0&&
    prior.reconciliation?.state==='Finished'&&prior.reconciliation.total===prior.rows&&prior.reconciliation.matched===prior.run.counts.applied&&prior.reconciliation.held===prior.run.counts.held&&
    ['missing','changed','duplicates','unknown','rejected'].every(k=>prior.reconciliation[k]===0)&&prior.rowAccounting.checked===prior.rows&&prior.rowAccounting.uniqueAppliedTargetIds===prior.run.counts.applied,'terminal_report_not_exact_trace_only_failure');
  check(os.freemem()>=1.5*2**30&&os.freemem()/os.totalmem()>=0.12,'host_memory_guard');
  const fixture=path.resolve(root,prior.fixture.path,'learners.csv'),bytes=fs.readFileSync(fixture);check(sha(bytes)===prior.fixture.sha256&&bytes.length===prior.fixture.bytes,'sealed_fixture_changed');
  const expected=oracle(bytes,prior.rows);check(expected.totals.applied===prior.run.counts.applied&&expected.totals.held===prior.run.counts.held&&expected.totals.duplicate===0,'terminal_csv_oracle_changed');
  const evidencePath=path.join(path.dirname(source),'trace-followup-'+Date.now()+'.json');
  const evidence={status:'INCOMPLETE',startedAt:new Date().toISOString(),failedReport:path.relative(root,source),failedReportSha256:sha(priorBytes),planId:prior.planId,planHash:args[3],noApplicationMutation:true,counts:prior.run.counts};
  let browser;const actors=[];
  try{
    const {chromium,request:factory}=require(path.join(root,'tests/browser/node_modules/playwright'));
    const vars=readCredentials({});browser=await chromium.launch({...(process.env.PLAYWRIGHT_BROWSERS_PATH?{}:{channel:'msedge'}),headless:true,args:['--disable-background-networking','--disable-sync']});
    const operator=await auth(browser,vars,'Operator',30000,factory);actors.push(operator);
    const approver=await auth(browser,vars,'Approver',30000,factory);actors.push(approver);
    await browser.close();browser=null;
    check(operator.session.tenantId===approver.session.tenantId&&operator.session.actorId!==approver.session.actorId,'trace_role_separation');
    const get=(actor,route)=>request(actor,'GET',route).then(x=>x.body);
    const plan=await get(operator,'/plans/'+prior.planId),run=await get(operator,'/plans/'+prior.planId+'/run'),recon=await get(operator,'/plans/'+prior.planId+'/reconciliation');
    check(plan.id===prior.planId&&plan.state==='NeedsReconciliation'&&plan.contentHash===args[3]&&plan.snapshotId===prior.snapshotId&&plan.mappingId===prior.mappingId&&plan.mappingVersion===prior.mappingVersion&&plan.targetConnectionId===prior.targetConnectionId&&plan.approvalId===prior.approvalId&&run.plan.version===plan.version&&Object.keys(prior.run.counts).every(k=>prior.run.counts[k]===run.counts[k])&&Object.keys(prior.reconciliation).every(k=>prior.reconciliation[k]===recon[k]),'terminal_live_ledger_or_reconciliation_changed');
    const historical=await get(approver,'/approvals/'+prior.approvalEvidence.supersedesApprovalId),current=await get(approver,'/approvals/'+prior.approvalId);
    proof.assertRenewalChain(plan,historical,current,prior.approvalEvidence);
    const renewalPath=fs.realpathSync(path.resolve(root,prior.priorExecutionEvidence.report));
    check(!path.relative(baseDir,renewalPath).startsWith('..')&&path.basename(renewalPath)==='report.json','renewal_history_not_local');
    const renewalBytes=fs.readFileSync(renewalPath),renewal=JSON.parse(renewalBytes);
    check(sha(renewalBytes)===prior.priorExecutionEvidence.reportSha256&&renewal.status==='APPROVAL_RENEWED_PAUSED_NO_DISPATCH'&&renewal.planId===plan.id&&renewal.validation.contentHash===plan.contentHash&&
      renewal.renewalEvidence.verified&&renewal.renewalEvidence.supersededApprovalId===historical.id&&renewal.renewalEvidence.approvedApprovalId===current.id&&
      Date.parse(renewal.renewalEvidence.expiredApprovalExpiresAt)===Date.parse(historical.expiresAt)&&Date.parse(prior.approvalEvidence.expiresAt)===Date.parse(current.expiresAt), 'trace_renewal_prior_history_or_expiry_changed');
    check(current.reviewerId===approver.session.actorId&&historical.reviewerId===approver.session.actorId&&current.requesterId===plan.createdBy&&historical.requesterId===plan.createdBy,'trace_role_or_creator_mismatch');
    const scope=proof.readRenewalScope(localCommand,plan,historical,current);evidence.immutableMembership=scope.summary;
    const samples=proof.chooseGenerationSamples(scope.rows,expected.rows),first=samples.find(x=>!x.renewal);
    const fetchTrace=async (item,field)=>get(operator,'/trace/'+encodeURIComponent(plan.targetConnectionId)+'/'+encodeURIComponent(item.targetId)+'/'+field);
    // Reproduce the precise original first-row predicate, differing only by
    // incorrectly demanding the current plan approval. No raw learner data.
    const original=await fetchTrace(first.item,'employeeNumber');
    const oldPredicate=proof.fieldChecks(original,plan,first.item,first.truth,'employeeNumber',prior.approvalId,first.sourceHash);
    const correctPredicate=proof.fieldChecks(original,plan,first.item,first.truth,'employeeNumber',historical.id,first.sourceHash);
    check(!oldPredicate.approval&&Object.entries(oldPredicate).every(([k,v])=>k==='approval'||v)&&Object.values(correctPredicate).every(Boolean),'original_failure_not_solely_current_approval_assumption');
    evidence.originalFailure={row:first.item.sourceRow,field:'employeeNumber',oldAssertionApprovalId:prior.approvalId,actualAttemptApprovalId:original.approvalId,checks:oldPredicate,correctChecks:correctPredicate};
    evidence.traceEvidence=await proof.verifySamples(samples,plan,fetchTrace);
    const final=await get(operator,'/plans/'+plan.id),finalRun=await get(operator,'/plans/'+plan.id+'/run'),finalRecon=await get(operator,'/plans/'+plan.id+'/reconciliation');
    check(final.version===plan.version&&final.state===plan.state&&final.contentHash===plan.contentHash&&final.approvalId===plan.approvalId&&Object.keys(run.counts).every(k=>finalRun.counts[k]===run.counts[k])&&Object.keys(prior.reconciliation).every(k=>finalRecon[k]===recon[k]),'terminal_scope_changed_during_read_only_proof');
    evidence.finalPlan={state:final.state,version:final.version,approvalId:final.approvalId};
    evidence.reconciliation=prior.reconciliation;evidence.status='PASS_READ_ONLY_TRACE_AND_IMMUTABLE_APPROVAL_SCOPE';
  }catch(error){evidence.status='FAILED_READ_ONLY_TRACE_PROOF';evidence.error=error instanceof Stop?error.code:'unexpected_trace_proof_error';process.exitCode=2;}
  finally {if(browser)await browser.close().catch(()=>{});for(const a of actors)await a.requestContext.dispose().catch(()=>{});evidence.finishedAt=new Date().toISOString();fs.writeFileSync(evidencePath,JSON.stringify(evidence,null,2)+'\n',{flag:'wx'});console.log(JSON.stringify({status:evidence.status,error:evidence.error||null,path:path.relative(root,evidencePath),originalFailure:evidence.originalFailure,summary:evidence.immutableMembership,trace:evidence.traceEvidence?.generations}));}
}
main().catch(error=>{console.error(error instanceof Stop?error.code:'trace_proof_preflight_failed');process.exitCode=2;});
