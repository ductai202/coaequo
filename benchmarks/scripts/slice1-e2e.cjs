/* Local synthetic S01 authenticated E2E/benchmark. No provider calls, no credential output. */
'use strict';
const fs = require('node:fs'), path = require('node:path'), os = require('node:os');
const crypto = require('node:crypto'), { performance } = require('node:perf_hooks');
const { spawnSync, execFile } = require('node:child_process');
const root = path.resolve(__dirname, '../..'), base = 'http://localhost:5080';
const compose = ['compose','--env-file','deploy/.env','-f','deploy/compose.yaml'];
const sleep = ms => new Promise(resolve => setTimeout(resolve,ms));
const sha = b => crypto.createHash('sha256').update(b).digest('hex');
class Stop extends Error { constructor(code) { super(code); this.code=code; } }
function check(ok, code) { if (!ok) throw new Stop(code); }
function integer(s,min,max) { const n=Number(s);check(Number.isInteger(n)&&n>=min&&n<=max,'bad_integer_option');return n; }
function options(args) {
  const out={rows:10000,seed:42,target:'secondary',minutes:10,executionMinutes:null,stallMinutes:4,confirmed:false,verifyOnly:false,authOnly:false,prepareFixture:false,fixtureDir:null,smokeUnique:false,resumeValidatedReport:null,resumeSealedReport:null,resumePausedReport:null,renewExpiredPausedApproval:false,confirmResumeAfterRenewal:false,expectedPlanHash:null};
  for(let i=0;i<args.length;i++){const k=args[i];if(k==='--confirm-fresh-synthetic-target')out.confirmed=true;
    else if(k==='--verify-only')out.verifyOnly=true;
    else if(k==='--auth-only')out.authOnly=true;
    else if(k==='--prepare-fixture')out.prepareFixture=true;
    else if(k==='--smoke-unique')out.smokeUnique=true;
    else if(k==='--fixture-dir')out.fixtureDir=args[++i];
    else if(k==='--resume-validated-report')out.resumeValidatedReport=args[++i];
    else if(k==='--resume-sealed-report')out.resumeSealedReport=args[++i];
    else if(k==='--resume-paused-report')out.resumePausedReport=args[++i];
    else if(k==='--renew-expired-paused-approval')out.renewExpiredPausedApproval=true;
    else if(k==='--confirm-resume-after-renewal')out.confirmResumeAfterRenewal=true;
    else if(k==='--expected-plan-hash')out.expectedPlanHash=args[++i];
    else if(k==='--rows')out.rows=integer(args[++i],1,100000);
    else if(k==='--seed')out.seed=integer(args[++i],0,2147483647);
    else if(k==='--target')out.target=args[++i];
    else if(k==='--stage-minutes')out.minutes=integer(args[++i],1,45);
    else if(k==='--execution-minutes')out.executionMinutes=integer(args[++i],1,240);
    else if(k==='--stall-minutes')out.stallMinutes=integer(args[++i],1,4);
    else throw new Stop('unknown_option');
  }
  out.executionMinutes=out.executionMinutes??out.minutes;
  check(['primary','secondary'].includes(out.target),'idempotent_demo_target_required');
  if(out.smokeUnique)check(out.rows===8&&!out.fixtureDir,'unique_smoke_requires_exactly_eight_new_rows');
  check(!out.renewExpiredPausedApproval||!!out.resumePausedReport,'renewal_requires_explicit_paused_report');
  check(!out.confirmResumeAfterRenewal||out.renewExpiredPausedApproval,'combined_resume_requires_explicit_renewal');
  if(!out.verifyOnly&&!out.authOnly&&!out.prepareFixture)check(out.confirmed,'explicit_fresh_synthetic_target_confirmation_required');
  return out;
}
function csv(text) {
  // Independent simple RFC4180 parser for generated headers/quoted multiline fields.
  let cell='', row=[], result=[], quoted=false, ended=false;
  for(let i=0;i<text.length;i++){
    const c=text[i];
    if(quoted){if(c==='"'){if(text[i+1]==='"'){cell+='"';i++;}else{quoted=false;ended=true;}}
      else cell+=c;continue;}
    if(c==='"'){check(cell===''&&!ended,'csv_quote');quoted=true;continue;}
    if(c===','||c==='\n'||c==='\r'){row.push(cell);cell='';ended=false;
      if(c!==','){if(c==='\r'&&text[i+1]==='\n')i++;result.push(row);row=[];}continue;}
    check(!ended,'csv_trailing_quote');cell+=c;
  }
  check(!quoted,'csv_unclosed_quote');if(cell!==''||row.length){row.push(cell); result.push(row);}
  return result;
}
function oracle(bytes,expectedRows) {
  const parsed=csv(bytes.toString('utf8').replace(/^\uFEFF/,''));
  check(parsed.shift().join(',')==='tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version','fixture_header_changed');
  check(parsed.length===expectedRows,'fixture_row_count');
  const groups=new Map(),rows=new Map(),status={'1':'Active','2':'Inactive','3':'On leave'};
  parsed.forEach((cells,i)=>{
    check(cells.length===7,'fixture_column_count');
    const [source,identity,name,_mail,code,date,version]=cells;
    const rowNumber=i+2;
    const valid=!!source && /^\d{8}$/.test(identity) && !!name.trim() && !!status[code] &&
      /^\d{4}-\d{2}-\d{2}$/.test(date) && Number.isSafeInteger(Number(version)) && Number(version)>0;
    const expected={sourceRow:rowNumber,identity,state:valid?'Applied':'Held',
      fields:{employeeNumber:identity,legalName:name.trim().normalize('NFC'),status:status[code],hireDate:date,sourceVersion:Number(version)},
      sourceSignature:JSON.stringify(cells)};
    rows.set(rowNumber,expected);const group=groups.get(identity)||[];group.push(expected);groups.set(identity,group);
  });
  // Same natural identity + divergent canonical source data is a conflict, even if one looked eligible.
  for(const group of groups.values()){
    if(group.length<2)continue;
    if(new Set(group.map(r=>r.sourceSignature)).size>1)for(const r of group)r.state='Held';
    else for(const r of group.slice(1))r.state='Duplicate';
  }
  const totals={applied:0,held:0,duplicate:0};
  for(const row of rows.values())totals[row.state.toLowerCase()]++;
  return {rows,totals};
}
function localCommand(cmd,args,timeout=30000) {
  const r=spawnSync(cmd,args,{cwd:root,encoding:'utf8',timeout,windowsHide:true,maxBuffer:4*1024*1024});
  // Never print stderr or stdout from processes that may contain credentials.
  if(r.error||r.status!==0)throw new Stop('local_command_failed_'+cmd);
  return r.stdout.trim();
}
function renewalOnlyMode(config){return config.renewExpiredPausedApproval&&!config.confirmResumeAfterRenewal;}
function assertRenewalQuiescent(config,report){
  if(!renewalOnlyMode(config))return;
  const worker=localCommand('docker',[...compose,'ps','-a','-q','worker']);
  const target=localCommand('docker',[...compose,'ps','-q','target']);
  check([worker,target].every(id=>/^[a-f0-9]{12,64}$/i.test(id)),'renewal_worker_target_identity_unverified');
  const states=localCommand('docker',['inspect','--format','{{.State.Status}}',target,worker]).split(/\r?\n/);
  const dispatch=localCommand('docker',[...compose,'exec','-T','api','printenv','Coaequo__Execution__DispatchEnabled']);
  check(states.length===2&&states[0]==='running'&&states[1]==='exited'&&dispatch==='false',
    'renewal_requires_live_dispatch_false_and_worker_exited');
  (report.renewalQuiescenceChecks??=[]).push({atMs:Math.round(performance.now()-report.clockStart),target:states[0],worker:states[1],dispatchEnabled:false});
}
function readCredentials(config) {
  const p=path.join(root,'deploy/.env');check(fs.existsSync(p),'generated_local_config_missing');
  const vars={}; const allowed=new Set(['COAEQUO_ENABLE_SYNTHETIC_DISPATCH','COAEQUO_DEMO_PASSWORD_ENGINEER',
    'COAEQUO_DEMO_PASSWORD_APPROVER','COAEQUO_DEMO_PASSWORD_OPERATOR']);
  for(const line of fs.readFileSync(p,'utf8').split(/\r?\n/)){const split=line.indexOf('=');if(split<1)continue;
    const k=line.slice(0,split).trim();if(!allowed.has(k))continue;
    let value=line.slice(split+1).trim();if(/^["'].*["']$/.test(value))value=value.slice(1,-1);vars[k]=value;}
  // A persisted dev .env can differ from the running compose override. Renewal-only
  // relies on the live API env and exited worker proof, never the persisted flag.
  if(!renewalOnlyMode(config))check(vars.COAEQUO_ENABLE_SYNTHETIC_DISPATCH==='true','synthetic_dispatch_not_enabled');
  return vars;
}
async function auth(browser,vars,role,timeout,requestFactory) {
  const context=await browser.newContext({viewport:{width:1280,height:800}});
  const page=await context.newPage();page.setDefaultTimeout(Math.min(timeout,30000));
  await page.route('**/*',route=>{try{const u=new URL(route.request().url());
      if(u.protocol==='http:'&&['localhost','127.0.0.1'].includes(u.hostname)&&['5080','5556'].includes(u.port))return route.continue();
    }catch{} return route.abort();});
  const password=vars['COAEQUO_DEMO_PASSWORD_'+role.toUpperCase()];check(password&&password.length>8,'synthetic_role_credential_missing');
  await page.goto(base+'/api/v1/session/signin?returnUrl=%2Foverview',{waitUntil:'domcontentloaded'});
  const email=page.locator('input[name="login"],input[type="email"],#login').first();
  if(!(await email.isVisible())){
    const link=page.getByRole('link',{name:/log in with email|login with email|email/i}).first();
    if(await link.isVisible())await link.click();
  }
  await email.fill('coaequo-'+role.toLowerCase()+'@example.invalid');
  await page.locator('input[type="password"]').first().fill(password);
  await page.locator('button[type="submit"], input[type="submit"]').first().click();
  await page.waitForURL(u=>u.origin===base&&u.pathname!=='/signin-oidc',{timeout:Math.min(timeout,30000)});
  const r=await context.request.get(base+'/api/v1/session',{timeout:15000,maxRedirects:0});
  check(r.status()===200,'real_oidc_session_missing_'+role);
  const session=await r.json();await r.dispose();
  check(session.roles?.includes(role)&&!!session.csrfToken&&!!session.actorId&&!!session.tenantId&&!session.platform,
    'real_oidc_role_mismatch_'+role);
  // Keep the authentic local Dex cookie jar in memory only, then release Chromium context.
  // The isolated APIRequestContext uses the exact same authenticated session, no fabricated cookies or auth shortcut.
  const storageState=await context.storageState();
  const requestContext=await requestFactory.newContext({storageState,baseURL:base});
  await context.close();
  try{
    const checkResponse=await requestContext.get('/api/v1/session',{timeout:15000,maxRedirects:0});
    check(checkResponse.status()===200,'real_session_transfer_failed_'+role);
    const transferred=await checkResponse.json();await checkResponse.dispose();
    check(transferred.actorId===session.actorId&&transferred.tenantId===session.tenantId&&
      transferred.csrfToken===session.csrfToken&&transferred.roles?.includes(role),'real_session_transfer_mismatch_'+role);
    return {requestContext,session:transferred};
  }catch(error){await requestContext.dispose();throw error;}
}
async function request(actor,method,route,data,timeout=30000,expected=[200,201,202]) {
  check(route.startsWith('/')&&!route.startsWith('//'),'invalid_api_route');
  const config={method,headers:{'X-CSRF-Token':actor.session.csrfToken},timeout,maxRedirects:0,failOnStatusCode:false};
  if(data?.multipart)config.multipart=data.multipart;else if(data!==undefined)config.data=data;
  const response=await actor.requestContext.fetch(base+'/api/v1'+route,config);
  const status=response.status();let json=null;
  try{json=await response.json();}catch{}
  await response.dispose();
  // Only bounded server code and route path class are returned; never the full response or error.
  if(!expected.includes(status)){
    const code=typeof json?.code==='string'&&/^[a-z0-9_]{1,80}$/.test(json.code)?json.code:'response_status';
    throw new Stop('http_'+status+'_'+code);
  }
  return {status,body:json};
}
function bytesMem(value) {
  const match=/^([\d.]+)\s*([KMGT]i?B|B)/.exec(value);
  if(!match)return null;const n=Number(match[1]);const unit=match[2];
  const powers={B:1,KB:1000,MB:1e6,GB:1e9,TB:1e12,KiB:1024,MiB:1048576,GiB:1073741824,TiB:1099511627776};
  return powers[unit]?Math.round(n*powers[unit]):null;
}
function stats(report) {
  let timer=null,active=false,ids=[];
  try{ids=localCommand('docker',[...compose,'ps','-q','api','worker','postgres','target','target-db']).split(/\s+/).filter(Boolean);}
  catch{report.resourceNotes.push('Docker container discovery unavailable');}
  const sample=async()=>{
    if(active||!ids.length)return;active=true;
    try{const output=await new Promise((resolve,reject)=>execFile('docker',['stats','--no-stream','--format','{{.Name}}|{{.MemUsage}}|{{.CPUPerc}}',...ids],
      {cwd:root,encoding:'utf8',timeout:15000,windowsHide:true},(err,out)=>err?reject(err):resolve(out)));
      const metrics=output.trim().split(/\r?\n/).map(line=>{const [id,mem,cpu]=line.split('|');return {id,memoryBytes:bytesMem(mem||''),cpuPercent:Number.parseFloat(cpu)};}).filter(x=>x.id&&x.memoryBytes!==null&&Number.isFinite(x.cpuPercent));
      report.resources.push({atMs:Math.round(performance.now()-report.clockStart),metrics});
    }catch{report.resourceFailures++}finally{active=false}
  };
  timer=setInterval(()=>void sample(),10000);void sample();return async()=>{clearInterval(timer);while(active)await sleep(100);};
}
function capacitySample(config){
  const roots=new Set([path.parse(root).root]);
  if(process.platform==='win32'&&process.env.SystemDrive)roots.add(process.env.SystemDrive+'\\');
  const drives=[];
  for(const drive of roots){try{const s=fs.statfsSync(drive);drives.push({drive,availableBytes:s.bavail*s.bsize});}
    catch{drives.push({drive,availableBytes:null});}}
  const minGiB=config.rows>=100000?5:config.rows>=10000?2:0.5;
  return {drives,minFreeGiB:minGiB,meetsGuard:drives.every(d=>d.availableBytes!==null&&d.availableBytes>=minGiB*1024**3)};
}
function capacityGuard(config,report){
  const sample=capacitySample(config);
  report.diskPreflight={...sample,interpretation:'conservative local host guard; not a guarantee of enough Docker storage or an SLO'};
  if(!config.prepareFixture&&!config.authOnly)check(sample.meetsGuard,'insufficient_or_unknown_host_disk_capacity');
}
function hostCpuTick(){
  return os.cpus().reduce((sum,cpu)=>({idle:sum.idle+cpu.times.idle,
    total:sum.total+Object.values(cpu.times).reduce((a,b)=>a+b,0)}),{idle:0,total:0});
}
function cpuLoad(previous,current){
  const total=current.total-previous.total,idle=current.idle-previous.idle;
  return total>0?Math.round(1000*(total-idle)/total)/10:null;
}
async function acpiTemperature(){
  if(process.platform!=='win32')return {status:'unavailable',source:'ACPI Windows only'};
  // ACPI thermal zones are not guaranteed CPU core sensors. Record only plausible actual
  // observed values; no inferred temperature when the CIM class is absent/denied.
  const query=String.raw`$ErrorActionPreference='Stop'; try {$rows=@(Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature | ForEach-Object {[pscustomobject]@{current=[math]::Round(($_.CurrentTemperature/10)-273.15,1);critical=if($_.CriticalTripPoint){[math]::Round(($_.CriticalTripPoint/10)-273.15,1)}else{$null}}});ConvertTo-Json -InputObject $rows -Compress} catch {'[]'}`;
  try{
    const raw=await new Promise((resolve,reject)=>execFile('powershell',['-NoProfile','-NonInteractive','-Command',query],
      {encoding:'utf8',timeout:8000,windowsHide:true},(err,out)=>err?reject(err):resolve(out)));
    const parsed=JSON.parse(raw.trim());const data=(Array.isArray(parsed)?parsed:[parsed]).filter(z=>Number.isFinite(z.current)&&z.current>=0&&z.current<=120);
    if(!data.length)return {status:'unavailable',source:'Windows ACPI thermal zones (not CPU core)'};
    const margins=data.filter(z=>Number.isFinite(z.critical)&&z.critical>=60&&z.critical<=130).map(z=>z.critical-z.current);
    return {status:'observed',source:'Windows ACPI thermal zones (not CPU core)',zoneCount:data.length,
      maxCelsius:Math.max(...data.map(z=>z.current)),minCriticalMarginCelsius:margins.length?Math.min(...margins):null};
  }catch{return {status:'unavailable',source:'Windows ACPI thermal zones (not CPU core)'};}
}
async function watchdog(config,report){
  let active=false,stopped=false;
    const quietRenewal=renewalOnlyMode(config);
  const healthContainers=['target','worker'].map(service=>localCommand('docker',[...compose,'ps',...(quietRenewal&&service==='worker'?['-a']:[]),'-q',service]));
  if(quietRenewal)assertRenewalQuiescent(config,report);
  check(healthContainers.every(id=>/^[a-f0-9]{12,64}$/i.test(id)),'target_or_worker_container_not_verified');
  report.safetyChecks=[];report.cooldowns=[];
  report.hostGuardThresholds={highCpuPercent:70,highCpuConsecutiveSamples:3,lowAvailableRamGiB:1.5,lowRamPercent:10,
    lowRamConsecutiveSamples:2,criticalAvailableRamGiB:0.5,criticalRamPercent:3,criticalRamSamples:2,maxZoneCelsius:80,minCriticalMarginCelsius:10,severeZoneCelsius:90,
    severeCriticalMarginCelsius:5,cooldownMinSeconds:120,cooldownMaxSeconds:600,lowCpuResumePercent:50,
    minRamResumeGiB:1.5,minRamResumePercent:12,coolZoneCelsius:70,minResumeCriticalMarginCelsius:15,
    fallbackPeriodicBreakMinutes:20,temperatureInterpretation:'ACPI thermal zone if available, never inferred CPU core temperature'};
  let previousCpu=hostCpuTick(),highCpu=0,lowRam=0,criticalRam=0,lastTempProbe=-Infinity,thermal={status:'pending'};
  const checkOnce=async()=>{
    if(active||stopped||report.guardReason)return;active=true;
    try{
      const disk=capacitySample(config);let ready=false;
      try{const health=await fetch(base+'/health/ready',{signal:AbortSignal.timeout(4000),redirect:'error'});ready=health.status===200;}
      catch{}
      let targetWorkerRunning=false,targetWorkerStateVerified=false;
      try{
        const healthStatuses=await new Promise((resolve,reject)=>execFile('docker',
          ['inspect','--format','{{.State.Status}}',...healthContainers],
          {cwd:root,encoding:'utf8',timeout:6000,windowsHide:true},(err,out)=>err?reject(err):resolve(out)));
        const statuses=healthStatuses.trim().split(/\r?\n/);
                targetWorkerRunning=statuses.length===2&&statuses.every(value=>value==='running');
        targetWorkerStateVerified=quietRenewal
          ?statuses.length===2&&statuses[0]==='running'&&statuses[1]==='exited'
          :targetWorkerRunning;
      }catch{}
      const currentCpu=hostCpuTick(),cpuPercent=cpuLoad(previousCpu,currentCpu);previousCpu=currentCpu;
      const freeMemBytes=os.freemem(),totalMemBytes=os.totalmem(),freeMemPercent=100*freeMemBytes/totalMemBytes;
      if(performance.now()-lastTempProbe>=60000){thermal=await acpiTemperature();lastTempProbe=performance.now();}
      const host={atMs:Math.round(performance.now()-report.clockStart),cpuPercent,freeMemBytes,freeMemPercent,thermal};
      report.latestHost=host;
      report.safetyChecks.push({atMs:host.atMs,disk,apiReady:ready,targetWorkerRunning,targetWorkerStateVerified,workerExpectedState:quietRenewal?"exited":"running",host});
      highCpu=cpuPercent!==null&&cpuPercent>=70?highCpu+1:0;
      lowRam=freeMemBytes<1.5*1024**3||freeMemPercent<10?lowRam+1:0;
      const observed=thermal.status==='observed',margin=thermal.minCriticalMarginCelsius;
      const highTemp=observed&&(thermal.maxCelsius>=80||(margin!==null&&margin<=10));
      const severeTemp=observed&&(thermal.maxCelsius>=90||(margin!==null&&margin<=5));
      const criticalMemory=freeMemBytes<0.5*1024**3||freeMemPercent<3;
      criticalRam=criticalMemory?criticalRam+1:0;
      if(severeTemp)report.guardReason='runtime_severe_acpi_zone_temperature_park';
      else if(criticalRam>=2||(report.safetyChecks.length===1&&criticalMemory))
        report.guardReason='runtime_critical_available_host_ram_park';
      else if(report.safetyChecks.length===1&&!report.cooling&&
        (freeMemBytes<1.5*1024**3||freeMemPercent<10||(cpuPercent!==null&&cpuPercent>=85)))
        report.cooldownRequested={reason:'initial_host_load_or_memory_pre_auth_cooldown',atMs:host.atMs};
      else if(!report.cooling&&!report.cooldownRequested&&(highTemp||highCpu>=3||lowRam>=2))
        report.cooldownRequested={reason:highTemp?'acpi_zone_high':highCpu>=3?'sustained_host_cpu_load':'sustained_low_available_host_ram',atMs:host.atMs};
      if(!disk.meetsGuard)report.guardReason='runtime_disk_guard';
      else if(!ready)report.guardReason='runtime_api_readiness_guard';
      else if(!targetWorkerStateVerified)report.guardReason=quietRenewal?'runtime_renewal_worker_no_longer_exited':'runtime_target_worker_not_running';
    }finally{active=false}
  };
  await checkOnce();const timer=setInterval(()=>void checkOnce(),10000);
  return async()=>{stopped=true;clearInterval(timer);while(active)await sleep(100);};
}
function prepareData(config,out,report,budget){
  let fixturePath=path.join(out,'fixture');
  if(config.fixtureDir){
    const baseDir=fs.realpathSync(path.join(root,'artifacts','benchmarks'));
    fixturePath=fs.realpathSync(path.resolve(root,config.fixtureDir));
    const relative=path.relative(baseDir,fixturePath);
    check(relative&&!relative.startsWith('..')&&!path.isAbsolute(relative),'fixture_must_be_local_benchmark_artifact');
  }else if(config.smokeUnique){
    // Distinct employee numbers beyond both scale fixtures and UI demo identity; no target cleanup.
    fs.mkdirSync(fixturePath,{recursive:false});
    const start=90000000+crypto.randomInt(0,9000000);
    const make=(i,code,date='2024-01-01')=>['SMOKE-'+(start+i),String(start+i),'Synthetic auth smoke '+i,'smoke@example.invalid',code,date,'1'].join(',');
    const first=make(1,'1'),lines=[first,make(2,'2'),make(3,'3'),make(4,'1'),make(5,'1'),first,make(6,'9'),make(7,'03/04/2024')];
    const bytes=Buffer.from('tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version\n'+lines.join('\n')+'\n');
    fs.writeFileSync(path.join(fixturePath,'learners.csv'),bytes,{flag:'wx'});
    const authored={version:'s01-authenticated-smoke-v1',seed:config.seed,learnerRows:lines.length,
      sourcePolicy:'Explicit synthetic small auth smoke only; random isolated identity band above scale fixture',
      files:[{name:'learners.csv',encoding:'utf-8',logicalRows:lines.length,bytes:bytes.length,sha256:sha(bytes)}]};
    fs.writeFileSync(path.join(fixturePath,'manifest.json'),JSON.stringify(authored,null,2)+'\n',{flag:'wx'});
  }else localCommand('dotnet',['run','--project','src/Coaequo.DataGenerator','--no-build','--','--seed',String(config.seed),'--rows',String(config.rows),'--output',fixturePath],budget);
  const manifest=JSON.parse(fs.readFileSync(path.join(fixturePath,'manifest.json'),'utf8'));
  const file=manifest.files.find(f=>f.name==='learners.csv');
  const bytes=fs.readFileSync(path.join(fixturePath,'learners.csv'));
  check(manifest.version===(config.smokeUnique?'s01-authenticated-smoke-v1':'s01-learner-fixtures-v1')&&manifest.seed===config.seed&&manifest.learnerRows===config.rows&&file.logicalRows===config.rows&&sha(bytes)===file.sha256&&file.bytes===bytes.length,'generator_manifest_mismatch');
  report.fixture={version:manifest.version,sha256:file.sha256,bytes:file.bytes,logicalRows:file.logicalRows,path:path.relative(root,fixturePath)};
  const expected=oracle(bytes,config.rows);report.oracle=expected.totals;return {bytes,expected};
}
function loadResumeReport(config){
  const selected=config.resumeValidatedReport||config.resumeSealedReport||config.resumePausedReport;
  if(!selected)return null;
  check([config.resumeValidatedReport,config.resumeSealedReport,config.resumePausedReport].filter(Boolean).length===1&&!config.prepareFixture&&!config.authOnly&&!config.verifyOnly&&!config.fixtureDir&&!config.smokeUnique,'resume_incompatible_options');
  const baseDir=fs.realpathSync(path.join(root,'artifacts','benchmarks'));
  const file=fs.realpathSync(path.resolve(root,selected));const relative=path.relative(baseDir,file);
  check(relative&&!relative.startsWith('..')&&!path.isAbsolute(relative)&&path.basename(file)==='report.json','resume_report_must_be_local_artifact');
  const prior=JSON.parse(fs.readFileSync(file,'utf8'));
  check(prior.rows===config.rows&&prior.seed===config.seed&&prior.targetAlias===config.target&&prior.snapshotId&&prior.fixture?.path,'resume_fixture_scope_mismatch');
  if(config.resumePausedReport){
    const terminal=prior.terminalPausedEvidence,c=terminal?.counts;
    const stoppedForComfort=prior.status==='INCOMPLETE_OR_FAILED'&&prior.stage==='execution'&&prior.error==='host_not_cooled_within_budget_stay_parked';
    const renewalOnly=prior.status==='APPROVAL_RENEWED_PAUSED_NO_DISPATCH'&&prior.stage==='renewalVerifiedPaused'&&
      prior.renewalEvidence?.verified===true&&prior.renewalEvidence?.approvedApprovalId===prior.approvalId&&
      prior.renewalEvidence?.newPlanVersion===terminal?.version&&prior.renewalEvidence?.requestAudit?.id&&prior.renewalEvidence?.decisionAudit?.id;
    check((stoppedForComfort||renewalOnly)&&
      prior.safeStop?.state==='Paused'&&terminal?.state==='Paused'&&terminal.version>0&&terminal.pauseAudit?.id&&
      terminal.pauseAudit.action==='plan.pause'&&terminal.ownedRunnerRemaining===0&&terminal.ownedBrowserProfileRemaining===0&&
      prior.validation?.contentHash&&prior.planId&&prior.approvalId&&prior.mappingId&&prior.mappingVersion&&prior.targetConnectionId&&
      c&&c.sending===0&&c.unknown===0&&c.rejected===0&&c.unchanged===0&&c.applied>0&&c.pending>0&&
      c.applied+c.pending===prior.validation.eligible&&c.held===prior.validation.held&&c.duplicate===prior.validation.duplicate&&
      c.applied+c.pending+c.held+c.duplicate===prior.rows,'resume_paused_evidence_invalid');
    const oldExpiry=Date.parse(terminal.approvalExpiresAt);
    check(prior.approvalEvidence?.requesterDifferent===true&&prior.approvalEvidence?.engineerSelfApprovalDenied===true&&
      prior.approvalEvidence?.hashBinding===true&&terminal.approvalExpiresAt===prior.approvalEvidence.expiresAt&&
      Number.isFinite(oldExpiry),'resume_current_approval_evidence_invalid');
    if(config.renewExpiredPausedApproval)
      check(oldExpiry<=Date.now(),'renewal_requires_actual_expired_current_approval');
    else check(oldExpiry>Date.now()+10*60000,'resume_current_approval_expired_or_insufficient_time');
    if(config.expectedPlanHash)check(config.expectedPlanHash===prior.validation.contentHash,'resume_explicit_hash_mismatch');
    config.expectedPlanHash=prior.validation.contentHash;
    check(/^[0-9a-f]{64}$/i.test(config.expectedPlanHash),'resume_paused_hash_invalid');
  }else if(config.resumeSealedReport){
    check(prior.status==='STOPPED_PRE_DISPATCH_HOST_COMFORT'&&prior.stage==='cooldown_before_mappingReview'&&
      prior.import?.status==='Sealed'&&!prior.mappingId&&!prior.planId&&!prior.approvalId&&!prior.run&&prior.safeStop?.sealedSnapshotPreserved&&
      prior.safeStop?.ownedRunnerRemaining===0&&prior.safeStop?.ownedBrowserProfileProcessesRemaining===0,'resume_requires_stopped_before_mapping_report');
  }else{
    const failedBeforeApproval=(prior.status==='INCOMPLETE_OR_FAILED'&&prior.stage==='independentApproval')||
      ((prior.status==='INCOMPLETE_OR_FAILED'||prior.status==='STOPPED_PRE_DISPATCH_HOST_COMFORT')&&
       prior.stage==='cooldown_before_independentApproval');
    check(failedBeforeApproval&&!prior.approvalId&&!prior.run&&prior.validation?.state==='Validated'&&
      prior.mappingId&&prior.mappingVersion&&prior.planId&&prior.targetConnectionId,'resume_requires_failed_before_approval_report');
    config.expectedPlanHash=prior.validation.contentHash||config.expectedPlanHash;
    check(typeof config.expectedPlanHash==='string'&&/^[0-9a-f]{64}$/i.test(config.expectedPlanHash),'resume_requires_independently_pinned_plan_hash');
  }
  config.fixtureDir=prior.fixture.path;config.smokeUnique=prior.fixture.version==='s01-authenticated-smoke-v1';
  return prior;
}
async function main(){
  const config=options(process.argv.slice(2));
  if(config.verifyOnly){
    const trial=Buffer.from('tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version\r\nT1,00000001,"Synthetic, ""quoted""\nname",sample@example.invalid,1,2024-01-01,1\r\nT1,00000001,"Synthetic, ""quoted""\nname",sample@example.invalid,1,2024-01-01,1\r\nT2,00000002,Other,sample@example.invalid,9,2024-01-01,1\r\n');
    const o=oracle(trial,3);check(o.totals.applied===1&&o.totals.duplicate===1&&o.totals.held===1,'oracle_selfcheck');
    console.log('PASS independent CSV/oracle self-check only (no application or benchmark run)');return;
  }
  const prior=loadResumeReport(config);
  const continuingPaused=!!config.resumePausedReport;
  const runId='s01-'+config.rows+'-'+Date.now(),out=path.join(root,'artifacts','benchmarks',runId);
  fs.mkdirSync(out,{recursive:false}); // parent is created by wrapper before this script starts below
  const clockStart=performance.now(),report={version:'s01-e2e-report-v1',runId,status:'INCOMPLETE',stage:'setup',
    rows:config.rows,seed:config.seed,targetAlias:config.target,startedAt:new Date().toISOString(),clockStart,
    environment:{platform:os.platform(),release:os.release(),logicalCpuCount:os.cpus().length,hostMemoryBytes:os.totalmem(),
      node:process.version},times:{},resources:[],resourceFailures:0,resourceNotes:[],
    executionBudgetMinutes:config.executionMinutes,progressStallMinutes:config.stallMinutes,resourceSampleIntervalSeconds:10,resourceInterpretation:'sampled Docker container memory, CPU; not process GC nor true peak; host memory may differ from Docker allocation',
    notes:['synthetic local OIDC; no provider calls','fresh target asserted locally by authorized operator; validation independently checks no pre-existing target effects']};
  let priorTotals=null;
  if(continuingPaused){
    const previousExecutionMs=prior.cumulative?.executionWallMs??prior.times.execution;
    const previousCooldownMs=prior.cumulative?.executionCooldownMs??(prior.cooldowns||[])
      .filter(x=>x.scope==='execution').reduce((sum,x)=>sum+(x.elapsedMs||0),0);
    const previousRunnerWallMs=prior.cumulative?.runnerWallAcrossSegmentsMs??prior.elapsedMs;
    let preparation=null;
    const initialId=prior.cumulative?.initialPreparation?.runId||prior.resumedFrom?.runId;
    if(typeof initialId==='string'&&/^s01-\d+-\d+$/.test(initialId)){
      const prepPath=path.join(root,'artifacts','benchmarks',initialId,'report.json');
      if(fs.existsSync(prepPath)){
        const prep=JSON.parse(fs.readFileSync(prepPath,'utf8'));
        if(prep.planId===prior.planId&&prep.validation?.contentHash===prior.validation.contentHash&&!prep.approvalId&&!prep.run)
          preparation={runId:initialId,report:path.relative(root,prepPath),elapsedMs:prep.elapsedMs,startedAt:prep.startedAt,finishedAt:prep.finishedAt,times:prep.times};
      }
    }
    const start=Date.parse(report.startedAt),previousFinish=Date.parse(prior.finishedAt);
    check(Number.isFinite(previousFinish)&&start>=previousFinish,'prior_paused_report_time_unverified');
    const earlierGap=prior.cumulative?.outsideRunnerPauseMs??
      (preparation?Math.max(0,Date.parse(prior.startedAt)-Date.parse(preparation.finishedAt)):0);
    priorTotals={previousExecutionMs,previousCooldownMs,previousRunnerWallMs,
      initialPreparation:preparation,previousApplied:prior.terminalPausedEvidence.counts.applied,
      outsideRunnerPauseMs:earlierGap+start-previousFinish};
    check([previousExecutionMs,previousCooldownMs,previousRunnerWallMs,priorTotals.outsideRunnerPauseMs].every(Number.isFinite)&&
      previousExecutionMs>=previousCooldownMs&&previousCooldownMs>=0,'prior_timing_evidence_invalid');
    report.priorExecutionEvidence={report:config.resumePausedReport,reportSha256:sha(fs.readFileSync(path.resolve(root,config.resumePausedReport))),
      runId:prior.runId,executionWallMs:previousExecutionMs,executionCooldownMs:previousCooldownMs,
      settledCounts:prior.terminalPausedEvidence.counts,pauseAudit:prior.terminalPausedEvidence.pauseAudit,approvalId:prior.approvalId,
      priorSegments:prior.cumulative?.segments||[{runId:prior.runId,report:config.resumePausedReport}],initialPreparation:preparation};
  }
  let browser,stopStats,ticker,stopWatchdog,operatorActor,startedPlanId;const apiActors=[];const budget=config.minutes*60*1000,reason='Synthetic T14 '+runId;
  async function stage(name,action){
    if(report.guardReason)throw new Stop(report.guardReason);
    if(report.cooldownRequested){report.stage='cooldown_before_'+name;await coolDown(null);}
    report.stage=name;const start=performance.now();report.stageClock=start;save();
    try{const result=await action();if(report.guardReason)throw new Stop(report.guardReason);return result;}finally{report.times[name]=Math.round(performance.now()-start);save();}
  }
  async function coolDown(approved){
    const trigger=report.cooldownRequested||{reason:'scheduled_break_no_valid_thermal_sensor',atMs:Math.round(performance.now()-clockStart)};
    report.cooldownRequested=null;report.cooling=true;report.cooldowns??=[];
    const record={reason:trigger.reason,scope:approved?'execution':'before_next_stage',startedAtMs:Math.round(performance.now()-clockStart)};
    report.cooldowns.push(record);const started=performance.now();let paused=false;
    const ensureSafeCounts=q=>check(q.unknown===0&&q.rejected===0,'cooldown_uncertain_outcome_stay_parked');
    const fetchPlanRun=()=>request(operatorActor,'GET','/plans/'+approved.id+'/run').then(x=>x.body);
    const checkScope=p=>check(p.id===approved.id&&p.contentHash===approved.contentHash&&p.approvalId===approved.approvalId,'cooldown_plan_or_approval_changed');
    const controlAudit=async action=>{
      const page=(await request(operatorActor,'GET','/audit')).body;
      const event=page.items?.find(item=>item.action===action&&item.subjectId===approved.id&&
        item.actorId===operatorActor.session.actorId&&Date.parse(item.happenedAt)>=Date.now()-120000);
      check(event&&event.id,'cooldown_control_audit_missing_stay_parked');
      return {id:event.id,action:event.action,happenedAt:event.happenedAt};
    };
    try{
      if(report.guardReason)throw new Stop(report.guardReason);
      if(approved){
        let current=await fetchPlanRun();checkScope(current.plan);ensureSafeCounts(current.counts);
        if(['NeedsReconciliation','Completed'].includes(current.plan.state)&&current.counts.pending===0&&current.counts.sending===0){
          record.note='Already terminal, no active dispatch to pause.';return;
        }
        check(['Scheduled','Running'].includes(current.plan.state),'cooldown_plan_not_active');
        const pause=(await request(operatorActor,'POST','/plans/'+approved.id+'/pause',
          {expectedVersion:current.plan.version,reason:'Synthetic benchmark host cooling requested'},15000)).body;
        check(pause.state==='Paused','cooldown_pause_not_confirmed');paused=true;record.pausedVersion=pause.version;record.pausedAtMs=Math.round(performance.now()-clockStart);record.pauseAudit=await controlAudit('plan.pause');
        const settleDeadline=performance.now()+90000;
        do{
          if(report.guardReason)throw new Stop(report.guardReason);
          current=await fetchPlanRun();checkScope(current.plan);ensureSafeCounts(current.counts);
          check(current.plan.state==='Paused','cooldown_pause_state_changed');
          if(current.counts.sending===0)break;
          await sleep(1000);
        }while(performance.now()<settleDeadline);
        check(current.counts.sending===0,'cooldown_inflight_not_settled_stay_parked');
        record.settledCounts=current.counts;record.settledAtMs=Math.round(performance.now()-clockStart);
      }
      const coolStart=performance.now();const minimum=coolStart+120000,deadline=coolStart+600000;
      let good=0,lastSampleAt=-1;
      while(performance.now()<deadline){
        if(report.guardReason)throw new Stop(report.guardReason);
        const latest=report.latestHost;
        if(latest&&latest.atMs>lastSampleAt){
          lastSampleAt=latest.atMs;const temp=latest.thermal;
          const temperatureSafe=temp.status==='unavailable'||(temp.status==='observed'&&temp.maxCelsius<=70&&
            (temp.minCriticalMarginCelsius===null||temp.minCriticalMarginCelsius>=15));
          const safe=latest.cpuPercent!==null&&latest.cpuPercent<=50&&latest.freeMemBytes>=1.5*1024**3&&
            latest.freeMemPercent>=12&&temperatureSafe;
          good=safe?good+1:0;
          if(performance.now()>=minimum&&good>=3)break;
        }
        await sleep(5000);
      }
      check(performance.now()>=minimum&&good>=3,'host_not_cooled_within_budget_stay_parked');
      record.cooldownIdleMs=Math.round(performance.now()-coolStart);record.resumeHostObservation=report.latestHost;
      if(approved&&paused){
        const sessionResult=await request(operatorActor,'GET','/session');
        const session=sessionResult.body;
        check(session.actorId===operatorActor.session.actorId&&session.tenantId===operatorActor.session.tenantId&&
          !session.platform&&session.roles?.includes('Operator')&&!!session.csrfToken,'cooldown_operator_session_changed');
        operatorActor.session=session;
        const priorApproval=(await request(operatorActor,'GET','/approvals/'+approved.approvalId)).body;
        check(priorApproval.id===approved.approvalId&&priorApproval.planId===approved.id&&priorApproval.state==='Approved'&&
          priorApproval.contentHash===approved.contentHash&&priorApproval.requesterId!==priorApproval.reviewerId&&
          Date.parse(priorApproval.expiresAt)>Date.now()+10*60000&&performance.now()<clockStart+(4*60-10)*60000,
          'cooldown_approval_or_session_boundary_stay_parked');
        const latest=await fetchPlanRun();checkScope(latest.plan);ensureSafeCounts(latest.counts);
        check(latest.plan.state==='Paused'&&latest.counts.sending===0&&!report.guardReason,'cooldown_not_safe_to_resume');
        const resumed=(await request(operatorActor,'POST','/plans/'+approved.id+'/resume',
          {expectedVersion:latest.plan.version,reason:'Synthetic benchmark cooled and revalidated current approved plan'},15000)).body;
        check(['Scheduled','Running'].includes(resumed.state)&&resumed.contentHash===approved.contentHash&&
          resumed.approvalId===approved.approvalId,'cooldown_resume_not_verified');
        record.resumedVersion=resumed.version;record.resumeState=resumed.state;record.resumeAudit=await controlAudit("plan.resume");
      }else record.resumeState='ready_before_next_stage';
    }catch(error){record.note='Cooldown/settlement or current approval check failed. Preserve existing state; do not blindly resume.';throw error;}
    finally{
      report.cooling=false;report.cooldownRequested=null;record.elapsedMs=Math.round(performance.now()-started);save();
    }
  }
  function save(){
    if(priorTotals){
      const currentWall=performance.now()-clockStart;
      const currentExecution=report.times.execution??(report.stage==='execution'&&report.stageClock?performance.now()-report.stageClock:0);
      const segmentCooldown=(report.cooldowns||[]).filter(x=>x.scope==='execution')
        .reduce((sum,x)=>sum+(x.elapsedMs??(report.cooling?Math.max(0,currentWall-x.startedAtMs):0)),0);
      const executionWallMs=priorTotals.previousExecutionMs+currentExecution;
      const executionCooldownMs=priorTotals.previousCooldownMs+segmentCooldown;
      report.cumulative={executionWallMs:Math.round(executionWallMs),executionCooldownMs:Math.round(executionCooldownMs),
        nonCooldownExecutionWindowMs:Math.round(Math.max(0,executionWallMs-executionCooldownMs)),
        runnerWallAcrossSegmentsMs:Math.round(priorTotals.previousRunnerWallMs+currentWall),
        outsideRunnerPauseMs:Math.round(priorTotals.outsideRunnerPauseMs),initialPreparation:priorTotals.initialPreparation,
        elapsedIncludingInitialPreparationMs:Math.round(priorTotals.previousRunnerWallMs+currentWall+priorTotals.outsideRunnerPauseMs+(priorTotals.initialPreparation?.elapsedMs||0)),
        segments:[...report.priorExecutionEvidence.priorSegments,{runId,report:path.relative(root,path.join(out,'report.json'))}]};
    }
    const copy={...report};delete copy.clockStart;
    delete copy.stageClock;copy.stageElapsedMs=report.stageClock?Math.round(performance.now()-report.stageClock):null;
    copy.elapsedMs=Math.round(performance.now()-clockStart);
    fs.writeFileSync(path.join(out,'report.tmp.json'),JSON.stringify(copy,null,2)+'\n');
    fs.renameSync(path.join(out,'report.tmp.json'),path.join(out,'report.json'));
  }
  try{
    report.environment.dotnet=localCommand('dotnet',['--version']);
    try{report.environment.docker=localCommand('docker',['version','--format','{{.Server.Version}}']);}catch{report.environment.docker='unavailable';}
    try{report.environment.imageDigests=localCommand('docker',[...compose,'images','-q','api','worker','target']).split(/\r?\n/).filter(Boolean);}catch{report.environment.imageDigests=null;}
    try{report.environment.sourceRevision=localCommand('git',['rev-parse','HEAD']);report.environment.workingTree=localCommand('git',['status','--porcelain'])?'modified (not committed)':'clean';}catch{}
    capacityGuard(config,report);
    if(!config.prepareFixture){
      try{report.environment.activeBinaryHashes={
        api:localCommand('docker',[...compose,'exec','-T','api','sha256sum','/app/Coaequo.Api.dll','/app/Coaequo.Modules.dll']),
        worker:renewalOnlyMode(config)?'NOT_RUNNING_RENEWAL_ONLY':localCommand('docker',[...compose,'exec','-T','worker','sha256sum','/app/Coaequo.Worker.dll','/app/Coaequo.Modules.dll'])
      };}catch{report.environment.activeBinaryHashes=null;}
    }
    if(config.prepareFixture){check(!config.fixtureDir,'prepare_requires_new_fixture');await stage('generateFixture',()=>prepareData(config,out,report,budget));report.status='FIXTURE_PREPARED_ONLY';report.stage='finished';return;}
    stopStats=stats(report);ticker=setInterval(()=>{try{save();}catch{if(!report.resourceNotes.includes('interval_report_write_failed'))report.resourceNotes.push('interval_report_write_failed');}},10000);
    if(!config.authOnly)stopWatchdog=await watchdog(config,report);
    const vars=readCredentials(config);
    const {chromium,request:requestFactory}=require(path.join(root,'tests/browser/node_modules/playwright'));
    browser=await chromium.launch({...(process.env.PLAYWRIGHT_BROWSERS_PATH?{}:{channel:'msedge'}),headless:true,args:['--disable-background-networking','--disable-sync']});
    const actors=await stage('oidc',async()=>{
      const engineer=await auth(browser,vars,'Engineer',budget,requestFactory);apiActors.push(engineer);
      const approver=await auth(browser,vars,'Approver',budget,requestFactory);apiActors.push(approver);
      const operator=await auth(browser,vars,'Operator',budget,requestFactory);apiActors.push(operator);
      await browser.close();browser=null;
      check(new Set([engineer.session.actorId,approver.session.actorId,operator.session.actorId]).size===3,'oidc_actors_not_distinct');
      check(new Set([engineer.session.tenantId,approver.session.tenantId,operator.session.tenantId]).size===1,'oidc_tenant_mismatch');
      report.auth={separateActors:3,sameTenant:true,serverSession:true,ephemeralAuthenticatedCookieTransfer:true,ownedBrowserClosedBeforeWork:true};return {engineer,approver,operator};
    });
    if(config.authOnly){report.status='AUTH_PREFLIGHT_ONLY';report.stage='finished';return;}
    const {engineer,approver,operator}=actors;operatorActor=operator;
    const api=(actor,verb,route,body,timeout=30000,expected)=>request(actor,verb,route,body,timeout,expected).then(x=>x.body);
    const data=await stage(config.fixtureDir?'verifyFixture':'generateFixture',()=>prepareData(config,out,report,budget));
    if(prior)report.resumedFrom={runId:prior.runId,reason:continuingPaused?'Explicit operator resume of exact prior paused plan and existing approval, no new start or replay':prior.mappingId?'Explicit resume only if still validated with no approval or target dispatch; no automatic replay':'Explicit reuse of exact sealed synthetic snapshot after host-comfort stop before mapping; no re-upload'};
    const snapshot=prior?await stage('verifyExistingSnapshot',async()=>{
      const profile=await api(engineer,'GET','/snapshots/'+prior.snapshotId+'/profile');const value=profile.snapshot;
      check(profile.complete&&value.status==='Sealed'&&value.id===prior.snapshotId&&value.sha256===report.fixture.sha256&&value.read===config.rows&&value.accepted===config.rows&&value.rejected===0,'resume_snapshot_changed');
      report.snapshotId=value.id;report.import={status:value.status,read:value.read,accepted:value.accepted,rejected:value.rejected};return value;
    }):await stage('importProfile',async()=>{
      const source=await api(engineer,'POST','/connections',{name:'T14 CSV '+runId,kind:'CsvSource'});
      const uploaded=await api(engineer,'POST','/datasets/imports',{multipart:{
        file:{name:'learners.csv',mimeType:'text/csv',buffer:data.bytes},datasetName:'T14 '+runId,
        sourceConnectionId:source.id,encoding:'utf-8',delimiter:',',hasHeader:'true',duplicatePolicy:'new-snapshot'
      }},budget);
      check(!!uploaded.id,'snapshot_reference_missing');report.snapshotId=uploaded.id;save();
      const until=performance.now()+budget;let profile;
      while(performance.now()<until){if(report.guardReason)throw new Stop(report.guardReason);profile=await api(engineer,'GET','/snapshots/'+uploaded.id+'/profile');const s=profile.snapshot;
        report.import={status:s.status,read:s.read,accepted:s.accepted,rejected:s.rejected};
        if(s.status==='Sealed'&&profile.complete)break;
        if(['Failed','Cancelled','Inconsistent','Rejected'].includes(s.status))throw new Stop('snapshot_terminal_'+s.status);
        await sleep(1000);
      }
      check(profile?.snapshot?.status==='Sealed'&&profile.complete,'import_timeout');
      const s=profile.snapshot;check(s.sha256===report.fixture.sha256&&s.read===config.rows&&s.read===s.accepted+s.rejected,'import_accounting');
      check(s.rejected===0,'fixture_unexpected_rejection');
      return s;
    });
    const mapping=prior?.mappingId?await stage('verifyExistingMapping',async()=>{
      const value=await api(engineer,'GET','/mappings/'+prior.mappingId);
      check(value.id===prior.mappingId&&value.snapshotId===snapshot.id&&value.publishedVersion===prior.mappingVersion&&value.status==='Published'&&value.policyVersion===3,'resume_mapping_changed');
      report.mappingId=value.id;report.mappingVersion=value.publishedVersion;return value;
    }):await stage('mappingReview',async()=>{
      if(prior&&!prior.mappingId){
        const existing=await api(engineer,'GET','/mappings?limit=100');
        check(Array.isArray(existing)&&existing.length<100&&!existing.some(m=>m.snapshotId===snapshot.id),'existing_mapping_or_unverified_list_stop_no_duplicate');
      }
      let m=await api(engineer,'POST','/mappings',{snapshotId:snapshot.id,name:'T14 rules '+runId});
      report.mappingId=m.id;save();check(m.policyVersion===3,'mapping_policy_revision');
      const wanted={employeeNumber:'emp_no',legalName:'legal_name',status:'st_cd',sourceVersion:'source_version'};
      for(const field of m.fields){
        let decision='Accept',pipeline;
        if(field.targetField==='hireDate'){
          decision='Change';pipeline=[{op:'copy',source:'hire_date'},{op:'trim'},{op:'parseDate',format:'yyyy-MM-dd'}];
        }else{
          check(Object.hasOwn(wanted,field.targetField)&&field.suggestion.sourceField===wanted[field.targetField]&&field.suggestion.kind!=='Unresolved','rule_candidate_not_expected');
          if(field.targetField==='status'){
            const table=field.suggestion.pipeline.find(x=>x.op==='mapValue')?.table;
            check(table?.['1']==='Active'&&table?.['2']==='Inactive'&&table?.['3']==='On leave'&&!Object.hasOwn(table,'9'),'status_rule_mismatch');
          }
        }
        m=await api(engineer,'POST','/mappings/'+m.id+'/decisions',{targetField:field.targetField,decision,
          expectedVersion:m.revision,reason,...(pipeline?{pipeline}:{})});
      }
      m=await api(engineer,'POST','/mappings/'+m.id+'/publish',{expectedVersion:m.revision,reason});
      check(Number.isInteger(m.publishedVersion)&&m.status==='Published','mapping_not_published');
      report.mappingVersion=m.publishedVersion;return m;
    });
    const plan=continuingPaused?await stage('verifyExistingPausedPlan',async()=>{
      const terminal=prior.terminalPausedEvidence,p=await api(engineer,'GET','/plans/'+prior.planId);
      check(p.id===prior.planId&&p.state==='Paused'&&p.version===terminal.version&&p.approvalId===prior.approvalId&&
        p.contentHash===config.expectedPlanHash&&p.snapshotId===snapshot.id&&p.mappingId===mapping.id&&
        p.mappingVersion===mapping.publishedVersion&&p.targetConnectionId===prior.targetConnectionId&&
        p.createdBy===engineer.session.actorId&&p.total===snapshot.accepted&&p.rejected===0&&p.unchanged===0&&
        p.eligible===data.expected.totals.applied&&p.held===data.expected.totals.held&&p.duplicate===data.expected.totals.duplicate,
        'resume_paused_plan_exact_scope_mismatch');
      const actual=await api(operator,'GET','/plans/'+p.id+'/run');
      check(actual.plan.state==='Paused'&&actual.plan.version===terminal.version&&actual.plan.contentHash===p.contentHash&&
        actual.plan.approvalId===prior.approvalId&&Object.keys(terminal.counts).every(k=>actual.counts[k]===terminal.counts[k]),
        'resume_paused_ledger_counts_or_state_changed');
      report.planId=p.id;report.targetConnectionId=p.targetConnectionId;
      report.validation=prior.validation;report.priorPausedLedger={state:actual.plan.state,version:actual.plan.version,
        counts:actual.counts,pauseAudit:terminal.pauseAudit,report:config.resumePausedReport};
      return p;
    }):prior?.planId?await stage('verifyExistingValidatedPlan',async()=>{
      const p=await api(engineer,'GET','/plans/'+prior.planId);
      check(p.id===prior.planId&&p.state==='Validated'&&!p.approvalId&&p.contentHash===config.expectedPlanHash&&p.snapshotId===snapshot.id&&
        p.mappingId===mapping.id&&p.mappingVersion===mapping.publishedVersion&&p.targetConnectionId===prior.targetConnectionId&&
        p.createdBy===engineer.session.actorId&&p.total===snapshot.accepted&&p.rejected===0&&p.unchanged===0&&
        p.eligible===data.expected.totals.applied&&p.held===data.expected.totals.held&&p.duplicate===data.expected.totals.duplicate&&
        p.total===p.eligible+p.held+p.duplicate,'resume_plan_not_unapproved_exact_validated_scope');
      report.planId=p.id;report.targetConnectionId=p.targetConnectionId;
      report.validation={state:p.state,contentHash:p.contentHash,version:p.version,total:p.total,eligible:p.eligible,held:p.held,unchanged:p.unchanged,duplicate:p.duplicate,rejected:p.rejected};return p;
    }):await stage('validatePlan',async()=>{
      const target=await api(engineer,'POST','/connections',{name:'T14 '+config.target+' '+runId,kind:'LearnerSimulator',targetNamespace:config.target});
      let p=await api(engineer,'POST','/plans',{snapshotId:snapshot.id,mappingId:mapping.id,mappingVersion:mapping.publishedVersion,targetConnectionId:target.id});
      report.planId=p.id;report.targetConnectionId=target.id;save();
      p=await api(engineer,'POST','/plans/'+p.id+'/validate',{expectedVersion:p.version},budget);
      report.validation={state:p.state,contentHash:p.contentHash,version:p.version,total:p.total,eligible:p.eligible,held:p.held,unchanged:p.unchanged,duplicate:p.duplicate,rejected:p.rejected};
      check(p.state==='Validated'&&p.contentHash&&p.total===snapshot.accepted&&p.rejected===snapshot.rejected&&p.total===p.eligible+p.held+p.unchanged+p.duplicate,'validation_accounting');
      // Fresh idempotent target only. Stop BEFORE approval if an old benchmark or unknown external actor contaminated the target.
      check(p.unchanged===0&&p.eligible===data.expected.totals.applied&&p.held===data.expected.totals.held&&p.duplicate===data.expected.totals.duplicate,'independent_oracle_or_target_scope_mismatch');
      return p;
    });
    let resumeAnchor=continuingPaused?prior.terminalPausedEvidence:null;
    let resumeApprovalId=continuingPaused?prior.approvalId:null;
    let verifiedOldApproval=null;
    let approved=continuingPaused?await stage('verifyExistingIndependentApproval',async()=>{
      const a=await api(approver,'GET','/approvals/'+prior.approvalId);
      check(a.id===prior.approvalId&&a.planId===plan.id&&a.state==='Approved'&&a.contentHash===plan.contentHash&&
        a.requesterId===engineer.session.actorId&&a.reviewerId===approver.session.actorId&&a.requesterId!==a.reviewerId&&
        a.snapshotId===plan.snapshotId&&a.mappingVersion===plan.mappingVersion&&a.targetConnectionId===plan.targetConnectionId&&
        Date.parse(a.expiresAt)===Date.parse(prior.approvalEvidence.expiresAt)&&
        (config.renewExpiredPausedApproval?Date.parse(a.expiresAt)<=Date.now():Date.parse(a.expiresAt)>Date.now()+10*60000),
        'resume_existing_approval_missing_changed_or_invalid_expiry');
      verifiedOldApproval=a;
      const terminal=prior.terminalPausedEvidence;let cursor=null,found=null;
      for(let page=0;page<20;page++){
        const result=await api(operator,'GET','/audit'+(cursor?'?cursor='+encodeURIComponent(cursor):''));
        found=result.items?.find(x=>x.id===terminal.pauseAudit.id&&x.action==='plan.pause'&&x.subjectId===plan.id&&
          x.actorId===operator.session.actorId&&Date.parse(x.happenedAt)===Date.parse(terminal.pauseAudit.happenedAt));
        if(found||!result.nextCursor)break;cursor=result.nextCursor;
      }
      check(found,'resume_latest_pause_audit_unverified');
      if(prior.status==='APPROVAL_RENEWED_PAUSED_NO_DISPATCH'){
        const proof=prior.renewalEvidence;
        check(a.supersedesApprovalId===proof.supersededApprovalId&&a.remainingPending===terminal.counts.pending&&
          a.alreadyApplied===terminal.counts.applied,'resume_renewed_approval_history_or_ledger_mismatch');
        const historical=await api(approver,'GET','/approvals/'+proof.supersededApprovalId);
        check(historical.id===proof.supersededApprovalId&&historical.planId===plan.id&&historical.state==='Approved'&&
          historical.contentHash===plan.contentHash&&historical.version===proof.expiredApprovalVersion&&
          Date.parse(historical.expiresAt)===Date.parse(proof.expiredApprovalExpiresAt),'resume_superseded_approval_history_missing');
        for(const [audit,action,actor] of [[proof.requestAudit,'approval.renewal_requested',engineer],[proof.decisionAudit,'approval.renewal_approve',approver]]){
          let cursor=null,match=null;
          for(let page=0;page<20;page++){
            const result=await api(operator,'GET','/audit'+(cursor?'?cursor='+encodeURIComponent(cursor):''));
            match=result.items?.find(x=>x.id===audit.id&&x.action===action&&x.subjectId===a.id&&x.actorId===actor.session.actorId&&
              Date.parse(x.happenedAt)===Date.parse(audit.happenedAt));
            if(match||!result.nextCursor)break;cursor=result.nextCursor;
          }
          check(match,'resume_renewal_audit_chain_unverified');
        }
      }
      report.approvalId=a.id;report.approvalEvidence={...prior.approvalEvidence,verifiedExistingApproval:true,
        existingApprovalUnchanged:true,pauseAuditVerified:true,expiredAtVerification:config.renewExpiredPausedApproval};
      return plan;
    }):await stage('independentApproval',async()=>{
      let a=await api(engineer,'POST','/plans/'+plan.id+'/approval-requests',{expectedVersion:plan.version,reason});
      check(a.requesterId===engineer.session.actorId&&a.contentHash===plan.contentHash&&a.planId===plan.id,'approval_digest_binding');
      report.approvalId=a.id;save();
      const forbidden=await request(engineer,'POST','/approvals/'+a.id+'/decision',{expectedVersion:a.version,decision:'approve',reason},30000,[403]);
      check(forbidden.status===403,'self_approval_not_denied');
      a=await api(approver,'POST','/approvals/'+a.id+'/decision',{expectedVersion:a.version,decision:'approve',reason});
      check(a.reviewerId===approver.session.actorId&&a.requesterId!==a.reviewerId&&a.contentHash===plan.contentHash&&a.state==='Approved','independent_approval_failed');
      const p=await api(operator,'GET','/plans/'+plan.id);check(p.state==='Approved'&&p.contentHash===plan.contentHash&&p.approvalId===a.id,'current_approved_plan_mismatch');
      report.approvalEvidence={requesterDifferent:true,engineerSelfApprovalDenied:true,hashBinding:true,expiresAt:a.expiresAt};return p;
    });
    if(config.renewExpiredPausedApproval){
      // This is a separately authorised synthetic test action, not app-side automatic renewal.
      // Every mutation is ordinary API + independent real role, with a fresh paused version
      // and exact ledger before/after. A timeout or unexpected state stops without retry.
      approved=await stage('explicitExpiredApprovalRenewal',async()=>{
        const original=prior.terminalPausedEvidence,old=verifiedOldApproval;
        check(continuingPaused&&old?.id===prior.approvalId&&old.state==='Approved'&&
          Date.parse(old.expiresAt)<=Date.now()&&!report.guardReason,'renewal_expired_approved_proof_missing');
        const refreshRole=async(actor,role)=>{
          const fresh=await api(actor,'GET','/session');
          check(fresh.actorId===actor.session.actorId&&fresh.tenantId===actor.session.tenantId&&
            !fresh.platform&&fresh.roles?.includes(role)&&fresh.csrfToken,'renewal_role_session_changed');
          actor.session=fresh;
        };
        await refreshRole(engineer,'Engineer');await refreshRole(approver,'Approver');await refreshRole(operator,'Operator');
        const refreshedProfile=await api(engineer,'GET','/snapshots/'+snapshot.id+'/profile');
        check(refreshedProfile.complete&&refreshedProfile.snapshot?.id===snapshot.id&&refreshedProfile.snapshot.status==='Sealed'&&
          refreshedProfile.snapshot.sha256===report.fixture.sha256&&refreshedProfile.snapshot.read===config.rows&&
          refreshedProfile.snapshot.accepted===config.rows&&refreshedProfile.snapshot.rejected===0,'renewal_sealed_source_changed');
        const refreshedMapping=await api(engineer,'GET','/mappings/'+mapping.id);
        check(refreshedMapping.id===mapping.id&&refreshedMapping.snapshotId===snapshot.id&&
          refreshedMapping.snapshotHash===snapshot.sha256&&refreshedMapping.status==='Published'&&
          refreshedMapping.publishedVersion===mapping.publishedVersion&&refreshedMapping.policyVersion===old.policyVersion&&
          typeof refreshedMapping.hash==='string'&&refreshedMapping.hash===mapping.hash,'renewal_current_mapping_policy_changed');
        const connections=await api(engineer,'GET','/connections?limit=100');
        const target=Array.isArray(connections)&&connections.find(c=>c.id===plan.targetConnectionId);
        check(target&&target.kind==='LearnerSimulator'&&target.targetNamespace===config.target&&target.status==='Ready',
          'renewal_exact_target_connection_or_alias_changed');
        // Physical namespace/identity capability is pinned in the immutable plan digest;
        // the server renewal and later resume commands must revalidate it, never bypass.
        check(engineer.session.actorId===plan.createdBy&&approver.session.actorId!==engineer.session.actorId&&
          operator.session.actorId!==engineer.session.actorId&&operator.session.actorId!==approver.session.actorId,
          'renewal_independent_roles_changed');
        const currentPaused=async(version,approvalId)=>{
          const p=await api(engineer,'GET','/plans/'+plan.id);
          check(p.id===plan.id&&p.state==='Paused'&&p.version===version&&p.approvalId===approvalId&&
            p.contentHash===plan.contentHash&&p.snapshotId===snapshot.id&&p.mappingId===mapping.id&&
            p.mappingVersion===mapping.publishedVersion&&p.targetConnectionId===plan.targetConnectionId&&
            p.createdBy===engineer.session.actorId&&p.total===plan.total&&p.eligible===plan.eligible&&
            p.held===plan.held&&p.duplicate===plan.duplicate&&p.rejected===0&&p.unchanged===0,
            'renewal_current_paused_scope_or_version_changed');
          const run=await api(operator,'GET','/plans/'+plan.id+'/run');
          check(run.plan.state==='Paused'&&run.plan.version===version&&run.plan.approvalId===approvalId&&
            run.plan.contentHash===plan.contentHash&&Object.keys(original.counts).every(k=>run.counts[k]===original.counts[k])&&
            run.counts.pending>0&&run.counts.sending===0&&run.counts.unknown===0&&run.counts.rejected===0,
            'renewal_current_paused_ledger_changed');
          return {plan:p,operatorPlan:run.plan,counts:run.counts};
        };
        const assertScope=(a,state)=>{
          check(a?.id&&a.id!==old.id&&a.planId===plan.id&&a.state===state&&a.contentHash===plan.contentHash&&
            a.requesterId===engineer.session.actorId&&a.supersedesApprovalId===old.id&&
            a.snapshotId===plan.snapshotId&&a.mappingVersion===plan.mappingVersion&&a.targetConnectionId===plan.targetConnectionId&&
            a.policyVersion===old.policyVersion&&a.total===plan.total&&a.eligible===plan.eligible&&a.held===plan.held&&
            a.remainingPending===original.counts.pending&&a.alreadyApplied===original.counts.applied&&
            Date.parse(a.expiresAt)>Date.now()+10*60000,'renewal_response_scope_link_counts_or_expiry_mismatch');
        };
        const findAudit=async(action,subject,actor,notBefore)=>{
          let cursor=null;
          for(let page=0;page<20;page++){
            const value=await api(operator,'GET','/audit'+(cursor?'?cursor='+encodeURIComponent(cursor):''));
            const match=value.items?.find(x=>x.action===action&&x.subjectId===subject&&x.actorId===actor.session.actorId&&
              Date.parse(x.happenedAt)>=notBefore-5000);
            if(match)return {id:match.id,action:match.action,happenedAt:match.happenedAt};
            if(!value.nextCursor)break;cursor=value.nextCursor;
          }
          throw new Stop('renewal_required_audit_missing_keep_paused');
        };
        const recheckedOld=await api(approver,'GET','/approvals/'+old.id);
        check(recheckedOld.id===old.id&&recheckedOld.planId===plan.id&&recheckedOld.state==='Approved'&&
          recheckedOld.version===old.version&&recheckedOld.contentHash===old.contentHash&&
          recheckedOld.requesterId===old.requesterId&&recheckedOld.reviewerId===old.reviewerId&&
          Date.parse(recheckedOld.expiresAt)===Date.parse(old.expiresAt)&&Date.parse(recheckedOld.expiresAt)<=Date.now(),
          'renewal_current_expired_approval_changed');
        const before=await currentPaused(original.version,old.id);
        check(before.plan.allowedActions?.includes('approval-requests')&&!before.operatorPlan.allowedActions?.includes('resume'),
          'renewal_not_advertised_or_expired_resume_advertised');
        const renewalReason='Explicit authorized synthetic renewal after expired approval; same paused plan and remaining ledger';
        const evidence=report.renewalEvidence={authorizedSyntheticAction:true,requestedPlanVersion:original.version,
          supersededApprovalId:old.id,expiredApprovalVersion:old.version,expiredApprovalExpiresAt:old.expiresAt,
          contentHash:plan.contentHash,baselineCounts:before.counts,requestAttempted:false,decisionAttempted:false,verified:false};
        check(!report.guardReason&&!report.cooldownRequested,'renewal_host_guard_before_request_keep_paused');
        assertRenewalQuiescent(config,report);
        const requestAt=Date.now();evidence.requestAttempted=true;save();
        let next=await api(engineer,'POST','/plans/'+plan.id+'/approval-requests',{expectedVersion:before.plan.version,reason:renewalReason});
        assertScope(next,'Pending');check(next.reviewerId===null&&Number.isInteger(next.version),'renewal_pending_reviewer_or_version_invalid');
        const pendingVersion=next.version;
        evidence.requestedApprovalId=next.id;evidence.requestedApprovalVersion=pendingVersion;
        report.approvalId=next.id;save();
        const pending=await currentPaused(original.version+1,next.id);
        check(!pending.operatorPlan.allowedActions?.includes('resume')&&!pending.plan.allowedActions?.includes('approval-requests'),
          'renewal_pending_action_gate_mismatch');
        evidence.requestedPlanVersionAfter=pending.plan.version;
        evidence.requestAudit=await findAudit('approval.renewal_requested',next.id,engineer,requestAt);save();
        // Deliberate negative auth boundary against the exact pending synthetic renewal.
        check(!report.guardReason&&!report.cooldownRequested,'renewal_host_guard_before_self_approval_check');
        const forbidden=await request(engineer,'POST','/approvals/'+next.id+'/decision',
          {expectedVersion:pendingVersion,decision:'approve',reason:renewalReason},30000,[403]);
        check(forbidden.status===403,'renewal_self_approval_not_denied_keep_paused');
        const review=await api(approver,'GET','/approvals/'+next.id);
        assertScope(review,'Pending');check(review.version===pendingVersion&&review.reviewerId===null&&
          review.allowedActions?.includes('approve')&&review.allowedActions?.includes('reject'),'renewal_pending_review_version_or_permission_changed');
        const beforeDecision=await currentPaused(original.version+1,next.id);
        check(beforeDecision.plan.version===pending.plan.version&&!report.guardReason&&!report.cooldownRequested,
          'renewal_host_or_paused_version_changed_before_decision');
        assertRenewalQuiescent(config,report);
        const decisionAt=Date.now();evidence.decisionAttempted=true;save();
        next=await api(approver,'POST','/approvals/'+next.id+'/decision',
          {expectedVersion:review.version,decision:'approve',reason:'Independent synthetic approver reviews same hash and remaining ledger'});
        assertScope(next,'Approved');check(next.reviewerId===approver.session.actorId&&next.reviewerId!==next.requesterId&&
          next.reviewerId!==plan.createdBy&&next.version===pendingVersion+1&&Date.parse(next.expiresAt)===Date.parse(review.expiresAt),
          'renewal_independent_approval_or_version_invalid_keep_paused');
        evidence.approvedApprovalId=next.id;evidence.approvedApprovalVersion=next.version;save();
        const after=await currentPaused(original.version+2,next.id);
        check(after.operatorPlan.allowedActions?.includes('resume')&&!after.plan.allowedActions?.includes('approval-requests'),
          'renewal_approved_action_gate_mismatch_keep_paused');
        const historical=await api(approver,'GET','/approvals/'+old.id);
        check(historical.id===old.id&&historical.planId===old.planId&&historical.state==='Approved'&&historical.version===old.version&&
          historical.contentHash===old.contentHash&&historical.requesterId===old.requesterId&&historical.reviewerId===old.reviewerId&&
          Date.parse(historical.expiresAt)===Date.parse(old.expiresAt)&&historical.supersedesApprovalId===old.supersedesApprovalId,
          'renewal_superseded_history_changed_keep_paused');
        evidence.decisionAudit=await findAudit('approval.renewal_approve',next.id,approver,decisionAt);
        evidence.newPlanVersion=after.plan.version;evidence.finalCounts=after.counts;
        assertRenewalQuiescent(config,report);
        evidence.supersededHistoryPreserved=true;evidence.verified=true;
        report.approvalId=next.id;report.approvalEvidence={requesterDifferent:true,engineerSelfApprovalDenied:true,hashBinding:true,
          expiresAt:next.expiresAt,verifiedExistingApproval:true,renewedApproval:true,supersedesApprovalId:old.id,
          remainingPending:next.remainingPending,alreadyApplied:next.alreadyApplied,pauseAuditVerified:true};
        resumeApprovalId=next.id;
        resumeAnchor={...original,state:'Paused',version:after.plan.version,counts:after.counts,approvalExpiresAt:next.expiresAt,
          originalPausedVersion:original.version,renewalAudit:{request:evidence.requestAudit,decision:evidence.decisionAudit}};
        report.renewalEvidence.resumeExplicitlyAuthorized=config.confirmResumeAfterRenewal;
        return after.plan;
      });
      if(!config.confirmResumeAfterRenewal){
        report.status='APPROVAL_RENEWED_PAUSED_NO_DISPATCH';report.stage='renewalVerifiedPaused';
        report.safeStop={attempted:false,state:'Paused',note:'Renewal verified independently; no Operator resume authorized in this invocation.'};
        report.terminalPausedEvidence={...resumeAnchor,ownedRunnerRemaining:null,ownedBrowserProfileRemaining:null,
          note:'No resume or dispatch attempted. Verify owned process counts after this command exits and record zero before later explicit resume.'};
        return;
      }
    }
    const run=await stage('execution',async()=>{

      // OIDC cookie sessions are bounded four hours. Preserve a ten-minute window
      // for safe control/readback; neither cooldown nor deadline extends approval.
      const approvalCutoff=performance.now()+Date.parse(report.approvalEvidence.expiresAt)-Date.now()-10*60000;
      const sessionCutoff=clockStart+(4*60-10)*60000;
      const until=Math.min(performance.now()+config.executionMinutes*60000,approvalCutoff,sessionCutoff);
      check(Number.isFinite(until)&&until>performance.now(),'current_approval_or_session_budget_insufficient');
      report.executionEffectiveBudgetMinutes=Math.floor((until-performance.now())/60000);
      check(!report.guardReason,report.guardReason||'runtime_guard');
      if(continuingPaused){
        const terminal=resumeAnchor;
        const freshSession=await api(operator,'GET','/session');
        check(freshSession.actorId===operator.session.actorId&&freshSession.tenantId===operator.session.tenantId&&
          !freshSession.platform&&freshSession.roles?.includes('Operator')&&freshSession.csrfToken,'resume_operator_session_changed');
        operator.session=freshSession;
        const freshApproval=await api(operator,'GET','/approvals/'+resumeApprovalId);
        check(freshApproval.state==='Approved'&&freshApproval.planId===approved.id&&freshApproval.contentHash===approved.contentHash&&
          freshApproval.requesterId!==freshApproval.reviewerId&&Date.parse(freshApproval.expiresAt)===Date.parse(report.approvalEvidence.expiresAt)&&
          Date.parse(freshApproval.expiresAt)>Date.now()+10*60000,'resume_approval_expired_or_changed_no_reapprove');
        const currentRun=await api(operator,'GET','/plans/'+approved.id+'/run');
        check(currentRun.plan.state==='Paused'&&currentRun.plan.version===terminal.version&&
          currentRun.plan.contentHash===approved.contentHash&&currentRun.plan.approvalId===resumeApprovalId&&
          Object.keys(terminal.counts).every(k=>currentRun.counts[k]===terminal.counts[k])&&!report.guardReason,'resume_fresh_pause_state_mismatch');
        startedPlanId=approved.id;
        const resumed=await api(operator,'POST','/plans/'+approved.id+'/resume',{expectedVersion:terminal.version,reason:'Approved synthetic benchmark resume of same paused plan after host recovery'});
        check(['Scheduled','Running'].includes(resumed.state)&&resumed.contentHash===approved.contentHash&&
          resumed.approvalId===resumeApprovalId,'resume_existing_plan_not_verified');
        const audit=await api(operator,'GET','/audit');
        const event=audit.items?.find(x=>x.action==='plan.resume'&&x.subjectId===approved.id&&x.actorId===operator.session.actorId&&
          Date.parse(x.happenedAt)>=Date.now()-120000);
        check(event?.id,'resume_control_audit_missing');
        report.resumedExistingPlan={previousVersion:terminal.version,resumedVersion:resumed.version,
          priorApplied:terminal.counts.applied,priorPending:terminal.counts.pending,audit:{id:event.id,happenedAt:event.happenedAt}};
      }else{
        startedPlanId=approved.id;
        await api(operator,'POST','/plans/'+approved.id+'/start',{expectedVersion:approved.version,reason});
      }
      let current,lastApplied=continuingPaused?prior.terminalPausedEvidence.counts.applied:-1,lastMovementAt=performance.now(),lastBreakAt=performance.now();
      while(performance.now()<until){
        if(report.guardReason)throw new Stop(report.guardReason);
        current=await api(operator,'GET','/plans/'+approved.id+'/run');
        report.run={state:current.plan.state,counts:current.counts};save();
        const observed=current.counts;check(observed.unknown===0&&observed.rejected===0&&observed.applied<=data.expected.totals.applied&&observed.held===data.expected.totals.held&&observed.duplicate===data.expected.totals.duplicate,'unexpected_runtime_outcome_stop_no_retry');
        check(observed.applied>=lastApplied,'nonmonotonic_applied_count');
        if(observed.applied>lastApplied){lastApplied=observed.applied;lastMovementAt=performance.now();}
        report.executionProgress={applied:lastApplied,lastMovementMs:Math.round(performance.now()-lastMovementAt)};
        if(observed.pending>0||observed.sending>0)
          check(performance.now()-lastMovementAt<config.stallMinutes*60000,'runtime_no_monotonic_progress_pause_inspect');
        if(current.counts.pending===0&&current.counts.sending===0&&['NeedsReconciliation','Completed'].includes(current.plan.state))break;
        if(['Cancelled','Parked','Paused'].includes(current.plan.state))throw new Stop('run_not_complete_'+current.plan.state);
        const noThermalSensor=report.latestHost?.thermal?.status==='unavailable';
        const periodic=config.rows>=100000&&noThermalSensor&&performance.now()-lastBreakAt>=20*60000;
        if(report.cooldownRequested||periodic){await coolDown(approved);lastBreakAt=performance.now();lastMovementAt=performance.now();}
        await sleep(1000);
      }
      check(current&&['NeedsReconciliation','Completed'].includes(current.plan.state),'execution_timeout');
      const q=current.counts;
      check(Object.values(q).reduce((a,b)=>a+b,0)===plan.total&&q.pending===0&&q.sending===0&&q.unknown===0&&q.rejected===0&&q.unchanged===0,'run_state_accounting');
      check(q.applied===data.expected.totals.applied&&q.held===data.expected.totals.held&&q.duplicate===data.expected.totals.duplicate,'run_oracle_mismatch');
      return current;
    });
    const items=await stage('rowAccounting',async()=>{
      const rows=new Map(),until=performance.now()+budget;let page=run;
      while(true){
        for(const item of page.items){check(!rows.has(item.sourceRow),'duplicate_run_row');const truth=data.expected.rows.get(item.sourceRow);
          check(truth&&item.state===truth.state,'per_row_oracle_mismatch');if(item.state==='Applied')check(item.targetId&&item.targetVersion>0,'applied_receipt_missing');
          rows.set(item.sourceRow,item);}
        if(page.nextCursor===null)break;
        check(performance.now()<until,'row_accounting_timeout');
        page=await api(operator,'GET','/plans/'+approved.id+'/run?cursor='+page.nextCursor);
      }
      check(rows.size===snapshot.accepted,'run_row_coverage');
      const targetIds=[...rows.values()].filter(i=>i.state==='Applied').map(i=>i.targetId);
      check(new Set(targetIds).size===targetIds.length,'duplicate_target_ids');
      report.rowAccounting={checked:rows.size,uniqueAppliedTargetIds:targetIds.length};return rows;
    });
    const recon=await stage('reconciliation',async()=>{
      const q=await api(operator,'POST','/plans/'+approved.id+'/reconciliation',{expectedVersion:run.plan.version,reason},budget);
      report.reconciliation={state:q.state,total:q.total,matched:q.matched,missing:q.missing,changed:q.changed,duplicates:q.duplicates,unknown:q.unknown,held:q.held,deduplicated:q.deduplicated,rejected:q.rejected};
      check(q.state==='Finished'&&q.total===plan.total&&q.rejected===snapshot.rejected&&q.matched+q.missing+q.changed+q.duplicates+q.unknown+q.held+q.deduplicated===q.total,'reconciliation_accounting');
      check(q.matched===data.expected.totals.applied&&q.held===data.expected.totals.held&&q.deduplicated===data.expected.totals.duplicate&&q.missing===0&&q.changed===0&&q.duplicates===0&&q.unknown===0,'target_identity_version_value_reconciliation_failed');
      return q;
    });
    await stage('independentTraceSample',async()=>{
      const proof=require('./trace-proof.cjs');
      const renewal=report.approvalEvidence.renewedApproval;
      let selected;
      if(renewal){
        const historical=await api(approver,'GET','/approvals/'+report.approvalEvidence.supersedesApprovalId);
        const current=await api(approver,'GET','/approvals/'+report.approvalId);
        proof.assertRenewalChain(approved,historical,current,report.approvalEvidence);
        const scope=proof.readRenewalScope(localCommand,approved,historical,current);
        selected=proof.chooseGenerationSamples(scope.rows,data.expected.rows,items);
        report.traceMembershipEvidence=scope.summary;
      }else{
        const chosen=[];const statuses=new Set();
        for(const [rowNumber,item] of items){
          const truth=data.expected.rows.get(rowNumber);
          if(item.state!=='Applied'||!/^[a-zA-Z0-9 -]+$/.test(truth.fields.legalName))continue;
          if(!statuses.has(truth.fields.status)||chosen.length<5){chosen.push({item,truth,approvalId:report.approvalId});statuses.add(truth.fields.status);}
          if(chosen.length>=7&&statuses.size===3)break;
        }
        selected=chosen;
      }
      report.traceEvidence=await proof.verifySamples(selected,approved,(item,field)=>api(operator,'GET','/trace/'+encodeURIComponent(approved.targetConnectionId)+'/'+encodeURIComponent(item.targetId)+'/'+field));
    });
    // A successful synthetic scenario deliberately has held rows, not a claim that all rows wrote.
    report.finalPlan=(await api(operator,'GET','/plans/'+approved.id)).state;
    check(recon.held===0||report.finalPlan!=='Completed','held_rows_marked_completed');
    report.status='PASS_SYNTHETIC_ACCOUNTING_AND_MATCHED_TARGETS';report.stage='finished';
    const segmentExecutionSeconds=report.times.execution/1000;
    const segmentCoolingSeconds=(report.cooldowns||[]).filter(x=>x.scope==='execution').reduce((sum,x)=>sum+x.elapsedMs,0)/1000;
    const executingSeconds=segmentExecutionSeconds+(priorTotals?.previousExecutionMs||0)/1000;
    const coolingSeconds=segmentCoolingSeconds+(priorTotals?.previousCooldownMs||0)/1000;
    report.metrics={appliedRecords:recon.matched,executionSeconds:executingSeconds,executionCooldownSeconds:coolingSeconds,segmentAppliedRecords:recon.matched-(priorTotals?.previousApplied||0),segmentExecutionSeconds,segmentCooldownSeconds:segmentCoolingSeconds,
      nonCooldownExecutionWindowSeconds:Math.max(0,executingSeconds-coolingSeconds),
      appliedPerSecond:executingSeconds>0?recon.matched/executingSeconds:null,
      totalSeconds:Math.round(performance.now()-clockStart+(priorTotals?.previousRunnerWallMs||0))/1000,segmentWallSeconds:Math.round(performance.now()-clockStart)/1000};
  }catch(error){
    report.status='INCOMPLETE_OR_FAILED';report.error=error instanceof Stop?error.code:'unexpected_local_harness_error';
    // If a start was attempted, interruption of the runner alone is NOT a pause. Inspect the ordinary
    // operator plan API once, pause only Scheduled/Running at the observed current version, preserve all uncertainty.
    if(startedPlanId&&operatorActor){
      try{
        const current=(await request(operatorActor,'GET','/plans/'+startedPlanId,undefined,15000)).body;
        if(current.state==='Scheduled'||current.state==='Running'){
          const paused=(await request(operatorActor,'POST','/plans/'+startedPlanId+'/pause',
            {expectedVersion:current.version,reason:'Synthetic benchmark stopped by safety/timeout guard'},15000)).body;
          report.safeStop={attempted:true,state:paused.state,version:paused.version,
            note:'Future claims paused through authorized operator control; existing in-flight effects require normal reconciliation.'};
        }else report.safeStop={attempted:false,state:current.state,note:'No active new dispatch observed; preserved state.'};
      }catch{report.safeStop={attempted:true,state:'UNVERIFIED',note:'Could not verify/pause through authorized API. Worker may continue; operator must inspect current scoped state. No blind retry.'};}
    }
    process.exitCode=2;
  }finally{
    if(ticker)clearInterval(ticker);if(stopWatchdog)await stopWatchdog();if(stopStats)await stopStats();
    if(browser)await browser.close().catch(()=>{});
    for(const actor of apiActors)await actor.requestContext.dispose().catch(()=>{});
    const peaks={},cpuPeaks={};for(const sample of report.resources)for(const metric of sample.metrics){peaks[metric.id]=Math.max(peaks[metric.id]||0,metric.memoryBytes);cpuPeaks[metric.id]=Math.max(cpuPeaks[metric.id]||0,metric.cpuPercent);}report.observedMaxCpuPercentByContainer=cpuPeaks;
    report.observedMaxMemoryBytesByContainer=peaks;report.finishedAt=new Date().toISOString();save();
    console.log(JSON.stringify({runId,status:report.status,stage:report.stage,error:report.error||null,
      report:path.relative(root,path.join(out,'report.json')),import:report.import||null,validation:report.validation||null,run:report.run||null,reconciliation:report.reconciliation||null}));
  }
}
if(require.main===module){
  fs.mkdirSync(path.join(root,'artifacts','benchmarks'),{recursive:true});
  main().catch(error=>{console.error(error instanceof Stop?error.code:'harness_start_failed');process.exitCode=2;});
}
module.exports={root,sha,check,Stop,oracle,localCommand,readCredentials,auth,request};
