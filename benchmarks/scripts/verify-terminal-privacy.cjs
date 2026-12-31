'use strict';
// Exact synthetic fixture marker sample only, streamed and counted; no raw logs copied.
const fs=require('node:fs'),path=require('node:path'),readline=require('node:readline'),{spawn}=require('node:child_process');
const {root,sha,check,oracle,localCommand,Stop}=require('./slice1-e2e.cjs');
const compose=['compose','--env-file','deploy/.env','-f','deploy/compose.yaml'];
async function main(){
 const [reportArg,traceArg]=process.argv.slice(2);check(reportArg&&traceArg,'terminal_and_trace_reports_required');
 const reportPath=path.resolve(root,reportArg),tracePath=path.resolve(root,traceArg),source=fs.readFileSync(reportPath),traceBytes=fs.readFileSync(tracePath),r=JSON.parse(source),t=JSON.parse(traceBytes);
 check(path.dirname(reportPath)===path.dirname(tracePath)&&r.rows===100000&&t.status==='PASS_READ_ONLY_TRACE_AND_IMMUTABLE_APPROVAL_SCOPE'&&t.failedReportSha256===sha(source)&&t.planId===r.planId,'trace_report_scope_mismatch');
 const fixture=fs.readFileSync(path.join(root,r.fixture.path,'learners.csv'));check(sha(fixture)===r.fixture.sha256,'fixture_changed');
 const rows=oracle(fixture,r.rows).rows,sampleRows=[...new Set(t.traceEvidence.details.map(x=>x.row))];
 const markerSet=new Set();for(const row of sampleRows){const [sourceId,employeeNumber,legalName,email]=JSON.parse(rows.get(row).sourceSignature);for(const value of [sourceId,employeeNumber,legalName,email])if(value&&value.length>=5)markerSet.add(value);}
 const markers=[...markerSet];check(markers.length>=22,'insufficient_fixture_markers');
 const since=r.startedAt,until=t.finishedAt;check(Number.isFinite(Date.parse(since))&&Date.parse(until)>Date.parse(since),'invalid_log_window');
 const services=[];
 for(const name of ['api','worker','target']){
   const id=localCommand('docker',[...compose,'ps','-q',name]);check(/^[0-9a-f]{12,64}$/i.test(id),'service_identity_missing');
   const inspect=localCommand('docker',['inspect','--format','{{.Image}}|{{.State.StartedAt}}',id]).split('|');
   check(/^sha256:[0-9a-f]{64}$/.test(inspect[0])&&Date.parse(inspect[1])<=Date.parse(since),'service_restarted_in_window');
   const log=spawn('docker',['logs','--since',since,'--until',until,id],{cwd:root,windowsHide:true});
   let lines=0,matches=0;const readers=[log.stdout,log.stderr].map(stream=>readline.createInterface({input:stream,crlfDelay:Infinity}));
   for(const reader of readers)reader.on('line',line=>{lines++;if(markers.some(marker=>line.includes(marker)))matches++;});
   const code=await new Promise((resolve,reject)=>{log.once('error',reject);log.once('close',resolve);});check(code===0,'scoped_docker_log_read_failed');
   services.push({name,image:inspect[0],containerStartedAt:inspect[1],logLines:lines,matchingLines:matches});
 }
 const report={status:services.every(s=>s.matchingLines===0)?'PASS_SCOPED_ZERO_SYNTHETIC_MARKERS':'FAILED_SCOPED_SYNTHETIC_MARKERS',sourceReport:reportArg,sourceReportSha256:sha(source),traceReport:traceArg,traceReportSha256:sha(traceBytes),since,until,sampledRecords:sampleRows.length,markerTypes:markers.length,markerKinds:['source identity','employeeNumber','synthetic legal name','synthetic email'],services,limitations:'Exact marker substring search over current live API/Worker/Target container history in this specific time interval. No raw logs, marker values or credentials stored. Sample only; not comprehensive privacy or other environment guarantee.'};
 const out=path.join(path.dirname(reportPath),'privacy-followup-'+Date.now()+'.json');fs.writeFileSync(out,JSON.stringify(report,null,2)+'\n',{flag:'wx'});console.log(JSON.stringify({...report,report:path.relative(root,out)}));if(report.status.startsWith('FAILED'))process.exitCode=2;
}
main().catch(error=>{console.error(error instanceof Stop?error.code:'scoped_log_proof_failed');process.exitCode=2;});
