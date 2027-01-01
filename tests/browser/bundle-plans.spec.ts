import { expect, test } from '@playwright/test';
import { pageOf, setupApi, tenant } from './support';

const policy = { revisionId: 'policy-now', revision: 4, digest: 'a'.repeat(64) };
const pins = { policyRevisionId: policy.revisionId, policyRevision: policy.revision, policyDigest: policy.digest };
const summary = { id: 'bundle-a', planShape: 2, state: 'Draft', version: 1, createdBy: 'actor-engineer', createdAt: '2026-12-31T00:00:00Z', targetConnectionId: 'sim-a', namespaceId: 'namespace-a', learnerContract: 'sim-learner-v1', typedContract: 'sim-typed-v2', atomicParentPreconditions: true, ...pins, contentHash: null, digestContract: 'coaequo-bundle-logical-v1', total: 0, eligible: 0, held: 0, blocked: 0, unchanged: 0, duplicate: 0, rejected: 0, isStale: false, allowedActions: ['validate'] };
const snapshot = (id: string, sourceSystem: string, entityKind: string) => ({ id, datasetId: 'dataset-'+id, sourceConnectionId: 'source-'+id, status: 'Sealed', revision: 1, read: 3, accepted: 3, rejected: 0, sha256: 'b'.repeat(64), sourceSystem, entityKind });
const learner = snapshot('learner-snap', 'LegacyTms', 'learner');
const course = snapshot('course-snap', 'LegacyTms', 'course');
const lms = snapshot('lms-snap', 'LegacyLms', 'enrollment');
const target = snapshot('export-snap', 'TargetExport', 'learner');
const dataset = (name: string, snap: typeof learner) => ({ id: snap.datasetId, name, sourceConnectionId: snap.sourceConnectionId, latestSnapshot: snap });
const datasets = [dataset('Learner input', learner), dataset('Course input', course), dataset('LMS evidence', lms), dataset('Target export evidence', target)];
const mapping = (id: string, name: string, snap: typeof learner, pin = policy, status = 'Published') => ({ id, name, snapshotId: snap.id, entityKind: snap.entityKind, revision: 2, publishedVersion: status === 'Published' ? 2 : null, policy: pin, status });
const maps = [mapping('map-learner','Learner map',learner), mapping('map-course','Course map',course), mapping('map-stale','Old map',course,{...policy,revision:3}), mapping('map-draft','Draft map',course,policy,'Draft')];
const member = (id: string, snap: typeof learner, inputRole: string, mappingId?: string) => ({ id, snapshotId: snap.id, sourceConnectionId: snap.sourceConnectionId, sourceSystem: snap.sourceSystem, entityKind: snap.entityKind, inputRole, snapshotHash: snap.sha256, snapshotRevision: 1, schemaVersion: 1, schemaDigest: 'c'.repeat(64), parserVersion: 1, projectionRevision: 'typed-csv-v1', ...(mappingId ? { mappingId, mappingVersion: 2, mappingHash: 'd'.repeat(64) } : {}), accepted: 3, rejected: 0 });
const members = [member('mem-learner',learner,'write_input','map-learner'), member('mem-course',course,'write_input','map-course'), member('mem-lms',lms,'source_evidence'), member('mem-export',target,'target_evidence')];
const draft = { ...summary, members, impact: [] };
const validationMembers = [{...members[0],accepted:2},{...members[1],accepted:1}, {...member('mem-enrollment',snapshot('enroll-snap','LegacyTms','enrollment'),'write_input','map-enroll'),accepted:1}, members[2],members[3]];
const validationDraft = { ...draft, members:validationMembers };
const validated = { ...summary, state: 'Validated', version: 2, total: 4, eligible: 1, held: 1, blocked: 1, unchanged: 1, allowedActions: [], contentHash: 'e'.repeat(64), members:validationMembers, impact: [
  { entityKind:'learner', create:1, update:0, unchanged:0, held:1, blocked:0,duplicate:0,rejected:0,total:2 },
  { entityKind:'course', create:0, update:0, unchanged:1, held:0,blocked:0,duplicate:0,rejected:0,total:1 },
  { entityKind:'enrollment', create:0,update:0,unchanged:0,held:0,blocked:1,duplicate:0,rejected:0,total:1 },
] };
const item = { id: 'item-held', memberId: 'mem-learner', sourceRow: 2, entityKind: 'learner', state: 'Held', operation: 'none', reasonCode: 'learner_name_conflict', caseId: 'case-a', caseVersion: 2 };
const dependency = { id: 'edge-a', childItemId: 'child-a', parentKind: 'learner', parentItemId: 'item-held', referenceType: 'PlannedItem', state: 'Blocked', reasonCode: 'parent_held' };
const options = {
  'GET /bundle-plans': pageOf([]),
  'GET /connections': pageOf([{ id:'sim-a', name:'Synthetic destination', kind:'LearnerSimulator', status:'Ready', version: 1 }, { id:'source-a', name:'CSV source', kind:'CsvSource', status:'Ready', version:1 }]),
  'GET /datasets': pageOf(datasets),
  'GET /typed-mappings': maps,
  'GET /typed-mappings/policy': policy,
};
test('bundle creation selects actual current published typed mappings and evidence-only snapshots with exact pins', async ({ page }) => {
  const requests: unknown[] = [];
  const check = await setupApi(page, {
    ...options, 'POST /bundle-plans': req => { requests.push(req.postDataJSON()); return draft; }, 'GET /bundle-plans/bundle-a': draft,
  });
  await page.goto('/bundle-plans');
  await expect(page.getByRole('heading', { level: 1, name: 'Bundle plans' })).toBeVisible();
  const dest = page.getByRole('combobox', { name: 'Destination', exact: true });
  await dest.selectOption('sim-a');
  await expect(dest.locator('option[value="source-a"]')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Create bundle draft' })).toBeDisabled();
  const learnerMap = page.getByRole('combobox', { name: 'Published mapping for Learner input' });
  const courseMap = page.getByRole('combobox', { name: 'Published mapping for Course input' });
  await learnerMap.selectOption('map-learner');
  await courseMap.selectOption('map-course');
  await expect(courseMap.locator('option[value="map-stale"]')).toHaveCount(0);
  await expect(courseMap.locator('option[value="map-draft"]')).toHaveCount(0);
  await page.getByRole('checkbox', { name: 'Include LMS evidence' }).check();
  await page.getByRole('checkbox', { name: 'Include Target export evidence' }).check();
  await page.getByRole('button', { name: 'Create bundle draft' }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual({ targetConnectionId: 'sim-a', ...pins, members: [
    { snapshotId: learner.id, mappingId: 'map-learner', mappingVersion: 2 },
    { snapshotId: course.id, mappingId: 'map-course', mappingVersion: 2 },
    { snapshotId: lms.id }, { snapshotId: target.id },
  ] });
  await expect(page).toHaveURL(/\/bundle-plans\/bundle-a$/);
  await expect(page.getByRole('heading', { name: 'Pinned bundle members' })).toBeVisible();
  await expect(page.getByText('Source evidence only', { exact: true })).toBeVisible();
  await expect(page.getByText('Target evidence only', { exact: true })).toBeVisible();
  check();
});
test('evidence-only inputs cannot create a bundle and missing policy does not permit create', async ({ page }) => {
  const check = await setupApi(page, { ...options, 'GET /typed-mappings/policy': { status:404, body:{code:'business_policy_required'} } });
  await page.goto('/bundle-plans');
  await expect(page.getByText('A current business policy is required before creating or validating a bundle.', { exact:true })).toBeVisible();
  await expect(page.getByRole('button', { name:'Create bundle draft' })).toHaveCount(0);
  check();
});
test('selecting only comparison evidence cannot submit a bundle', async ({ page }) => {
  const check = await setupApi(page, options);
  await page.goto('/bundle-plans');
  await page.getByRole('combobox', { name:'Destination', exact:true }).selectOption('sim-a');
  await page.getByRole('checkbox', { name:'Include LMS evidence' }).check();
  await page.getByRole('checkbox', { name:'Include Target export evidence' }).check();
  await expect(page.getByRole('button', { name:'Create bundle draft' })).toBeDisabled();
  check();
});
test('validation posts expectedVersion only and renders impact, member, item and parent proof without execution controls', async ({ page }) => {
  const calls: unknown[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /bundle-plans/bundle-a': validationDraft,
    'POST /bundle-plans/bundle-a/validate': req => { calls.push(req.postDataJSON()); return validated; },
    'GET /bundle-plans/bundle-a/items': pageOf([item]),
    'GET /bundle-plans/bundle-a/dependencies': pageOf([dependency]),
  });
  await page.goto('/bundle-plans/bundle-a');
  await page.getByRole('button', { name:'Validate bundle', exact:true }).click();
  await expect.poll(() => calls.length).toBe(1);
  expect(calls[0]).toEqual({ expectedVersion: 1 });
  await expect(page.getByRole('heading', { name:'Impact by record type' })).toBeVisible();
  await expect(page.getByText('Validation and independent approval only. No target writes or dispatch are available.', { exact:true })).toBeVisible();
  await expect(page.getByText('item-held', { exact:true }).first()).toBeVisible();
  await expect(page.getByRole('link', { name:'case-a', exact:true })).toBeVisible();
  await expect(page.locator('article').filter({hasText:'child-a'}).getByText('item-held',{exact:true})).toBeVisible();
  await expect(page.getByRole('button', { name:'Validate bundle', exact:true })).toHaveCount(0);
  await expect(page.getByRole('button', { name:/approve|start run|dispatch|resume/i })).toHaveCount(0);
  await expect(page.getByRole('link', { name:/approve|start run|dispatch|resume/i })).toHaveCount(0);
  check();
});
test('item filters and dependency pagination use separate opaque cursors and reset on filter change', async ({ page }) => {
  const itemQueries: string[] = [], depQueries: string[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /bundle-plans/bundle-a': validated,
    'GET /bundle-plans/bundle-a/items': req => { const q = new URL(req.url()).searchParams; itemQueries.push(q.toString()); return q.has('cursor') ? pageOf([{...item,id:'second-item'}]) : q.has('kind') ? pageOf([]) : pageOf([item],'items-next'); },
    'GET /bundle-plans/bundle-a/dependencies': req => { const q = new URL(req.url()).searchParams; depQueries.push(q.toString()); return q.has('cursor') ? pageOf([{...dependency,id:'edge-b',parentItemId:'parent-b'}]) : pageOf([dependency],'edge-next'); },
  });
  await page.goto('/bundle-plans/bundle-a');
  await page.getByRole('button', { name:'Load more validation items' }).click();
  await expect(page.getByText('second-item', {exact:true})).toBeVisible();
  await page.getByRole('combobox', { name:'Record type',exact:true }).selectOption('enrollment');
  await page.getByRole('combobox', { name:'Status',exact:true }).selectOption('Blocked');
  await expect.poll(() => itemQueries.at(-1)).toBe('kind=enrollment&state=Blocked');
  expect(itemQueries).toContain('cursor=items-next');
  await page.getByRole('button', { name:'Load more dependencies' }).click();
  await expect(page.getByText('parent-b', {exact:true})).toBeVisible();
  expect(depQueries.at(-1)).toBe('cursor=edge-next');
  check();
});
test('stale policy and stale bundle are read only, despite advertised validate action', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': { ...policy, revision: 5, revisionId:'policy-new', digest:'f'.repeat(64) },
    'GET /bundle-plans/bundle-a': {...draft,isStale:true},
  });
  await page.goto('/bundle-plans/bundle-a');
  await expect(page.getByText('This bundle or its policy is out of date. Refresh and review before validating.', {exact:true})).toBeVisible();
  await expect(page.getByRole('button', {name:'Validate bundle'})).toHaveCount(0);
  check();
});
test('optimistic validation conflict clears actionable data and requires explicit refresh, never auto retries', async ({ page }) => {
  let reads=0, posts=0;
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /bundle-plans/bundle-a': () => {reads++; return reads===1 ? draft : {...draft,version:2};},
    'POST /bundle-plans/bundle-a/validate': () => {posts++; return {status:409,body:{code:'bundle_plan_changed'}};},
  });
  await page.goto('/bundle-plans/bundle-a');
  await page.getByRole('button',{name:'Validate bundle'}).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByRole('button',{name:'Validate bundle'})).toHaveCount(0);
  expect(reads).toBe(1); expect(posts).toBe(1);
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByRole('button',{name:'Validate bundle'})).toBeVisible();
  expect(reads).toBe(2);expect(posts).toBe(1);
  check();
});
test('reader role cannot validate despite advertised actions', async ({ page }) => {
  const check = await setupApi(page,{ 'GET /bundle-plans/bundle-a':draft },{...tenant,roles:['Auditor'],allowedActions:[]});
  await page.goto('/bundle-plans/bundle-a');
  await expect(page.getByRole('heading',{name:'Pinned bundle members'})).toBeVisible();
  await expect(page.getByRole('button',{name:'Validate bundle'})).toHaveCount(0);
  check();
});
test('revoked or foreign bundle response scrubs scoped data and never renders raw server details', async ({ page }) => {
  const check = await setupApi(page,{
    'GET /typed-mappings/policy':policy, 'GET /bundle-plans/bundle-a':draft,
    'POST /bundle-plans/bundle-a/validate':{status:403,body:{code:'scope_denied',detail:'foreign sensitive text'}},
  });
  await page.goto('/bundle-plans/bundle-a');
  await page.getByRole('button',{name:'Validate bundle'}).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByText('learner-snap',{exact:true})).toHaveCount(0);
  await expect(page.getByText('foreign sensitive text',{exact:false})).toHaveCount(0);
  check();
});
test('mobile bilingual bundle creation preserves selected member and destination through locale switch', async ({ page }) => {
  await page.setViewportSize({width:320,height:900});
  const check=await setupApi(page, options);
  await page.goto('/bundle-plans');
  await page.getByRole('combobox',{name:'Destination',exact:true}).selectOption('sim-a');
  await page.getByRole('combobox',{name:'Published mapping for Course input'}).selectOption('map-course');
  await page.getByRole('checkbox',{name:'Include LMS evidence'}).check();
  await page.getByRole('button',{name:'VI',exact:true}).click();
  await expect(page.getByRole('heading',{level:1,name:'Kế hoạch gói dữ liệu'})).toBeVisible();
  await expect(page.getByRole('combobox',{name:'Đích',exact:true})).toHaveValue('sim-a');
  await expect(page.getByRole('combobox',{name:'Ánh xạ đã công bố cho Course input'})).toHaveValue('map-course');
  await expect(page.getByRole('checkbox',{name:'Thêm LMS evidence'})).toBeChecked();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth)).toBe(true);
  check();
});
test('platform is denied bundle routes without any tenant data request', async ({ page }) => {
  const check=await setupApi(page,{}, {...tenant,tenantId:null,roles:['PlatformAdmin'],platform:true});
  await page.goto('/bundle-plans/bundle-a');
  await expect(page).toHaveURL(/\/denied$/);
  check();
});


test('server validation cap shows actual bounded numeric accounting, not truncated data or false success', async ({ page }) => {
  const check = await setupApi(page, {
    ...options,
    'POST /bundle-plans': {status:429,body:{code:'bundle_validation_cap_exceeded',memberCount:1,rowCount:3,byteCount:5000000,maxMembers:12,maxRows:500,maxBytes:4194304,detail:'untrusted raw server error'}},
  });
  await page.goto('/bundle-plans');
  await page.getByRole('combobox',{name:'Destination',exact:true}).selectOption('sim-a');
  await page.getByRole('combobox',{name:'Published mapping for Course input'}).selectOption('map-course');
  await page.getByRole('button',{name:'Create bundle draft'}).click();
  await expect(page.getByRole('alert')).toContainText('Bundle exceeds the validation-only limit.');
  await expect(page.getByText('5,000,000 / 4,194,304',{exact:true})).toBeVisible();
  await expect(page.getByText('untrusted raw server error',{exact:false})).toHaveCount(0);
  await expect(page).toHaveURL(/\/bundle-plans$/);
  check();
});
test('bundle list uses paged server cursor and reader has no create controls', async ({ page }) => {
  const queries: string[]=[];
  const check=await setupApi(page,{
    'GET /bundle-plans':req=>{const q=new URL(req.url()).searchParams; queries.push(q.toString()); return q.has('cursor')?pageOf([{...summary,id:'bundle-b'}]):pageOf([summary],'next-bundle');}
  },{...tenant,roles:['Auditor'],allowedActions:[]});
  await page.goto('/bundle-plans');
  await expect(page.getByRole('link',{name:'bundle-a'})).toBeVisible();
  await page.getByRole('button',{name:'Load more',exact:true}).click();
  await expect(page.getByRole('link',{name:'bundle-b'})).toBeVisible();
  expect(queries).toEqual(['','cursor=next-bundle']);
  await expect(page.getByRole('button',{name:'Create bundle draft'})).toHaveCount(0);
  check();
});


test('validated bundle list labels only recorded validation and asks the reader to open detail to reverify', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /bundle-plans': pageOf([{ ...summary, id:'bundle-recorded', state:'Validated', isStale:false, allowedActions:[], contentHash:'e'.repeat(64) }, { ...summary, id:'bundle-stale', state:'Validated', isStale:true, allowedActions:[], contentHash:'f'.repeat(64) }]),
  }, { ...tenant, roles:['Auditor'], allowedActions:[] });
  await page.goto('/bundle-plans');
  await expect(page.getByRole('link',{name:'bundle-recorded'})).toBeVisible();
  await expect(page.getByText('Recorded validation; open detail to reverify.', {exact:true})).toHaveCount(2);
  const stale = page.getByRole('listitem').filter({hasText:'bundle-stale'});
  await expect(stale).toContainText('Out of date');
  await page.getByRole('button',{name:'VI',exact:true}).click();
  await expect(page.getByText('Đã ghi nhận kiểm tra; mở chi tiết để xác minh lại.',{exact:true})).toHaveCount(2);
  check();
});

test('stale policy on approved bundle creates policy-change successor for selected pending items only', async ({ page }) => {
  const newerPolicy = { revisionId: 'policy-r5', revision: 5, digest: '9'.repeat(64) };
  const oldPlan = {
    ...summary, id: 'bundle-old', state: 'Approved', version: 4, isStale: true, allowedActions: [],
    contentHash: 'e'.repeat(64), manifestHash: 'd'.repeat(64), total: 2, eligible: 1, held: 1,
    members: [member('member-1', course, 'write_input', 'map-old')],
    impact: [],
  };
  const newMapping = {
    id: 'map-new', name: 'Course map rev 5', snapshotId: course.id, entityKind: 'course',
    policy: newerPolicy, revision: 2, publishedVersion: 2, status: 'Published',
  };
  const successorDraft = {
    ...summary, id: 'bundle-succ', parentPlanId: 'bundle-old', state: 'Draft', version: 1, isStale: false,
    policyRevisionId: newerPolicy.revisionId, policyRevision: newerPolicy.revision, policyDigest: newerPolicy.digest,
    allowedActions: ['validate'], members: [], impact: [],
  };
  const requests: any[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': newerPolicy,
    'GET /bundle-plans/bundle-old': oldPlan,
    'GET /bundle-plans/bundle-old/items': pageOf([
      { id: 'item-pending', memberId: 'member-1', sourceRow: 2, entityKind: 'course', state: 'Pending', operation: 'create', logicalDigest: 'a'.repeat(64) },
      { id: 'item-held', memberId: 'member-1', sourceRow: 3, entityKind: 'course', state: 'Held', operation: 'none', reasonCode: 'natural_identity_invalid' },
    ]),
    'GET /bundle-plans/bundle-old/dependencies': pageOf([]),
    'GET /typed-mappings': pageOf([newMapping]),
    'POST /bundle-plans/bundle-old/successors': req => { requests.push(req.postDataJSON()); return successorDraft; },
    'GET /bundle-plans/bundle-succ': successorDraft,
  });
  await page.goto('/bundle-plans/bundle-old');
  await expect(page.getByRole('heading', { name: 'Policy-change successor' })).toBeVisible();
  await expect(page.getByRole('checkbox', { name: /item-held/ })).toHaveCount(0);
  await page.getByRole('checkbox', { name: /item-pending/ }).check();
  await page.locator(`#successor-map-${course.id}`).selectOption('map-new');
  await page.getByRole('button', { name: 'Create policy-change successor', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Create policy-change successor' });
  await dialog.getByRole('textbox', { name: 'Reason', exact: true }).fill('Policy rev 5 transfer');
  await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toMatchObject({
    expectedPlanVersion: 4, selectedItemIds: ['item-pending'],
    policyRevisionId: 'policy-r5', policyRevision: 5, policyDigest: '9'.repeat(64),
    mappings: [{ snapshotId: course.id, mappingId: 'map-new', mappingVersion: 2 }],
    reason: 'Policy rev 5 transfer',
  });
  expect(requests[0].requestFingerprint).toMatch(/^[0-9a-f]{64}$/);
  await expect(page).toHaveURL(/\/bundle-plans\/bundle-succ$/);
  await expect(page.getByRole('link', { name: 'bundle-old', exact: true })).toBeVisible();
  check();
});

test('rejected bundle with newer policy never offers policy-change successor', async ({ page }) => {
  const newerPolicy = { revisionId: 'policy-r5', revision: 5, digest: '9'.repeat(64) };
  const rejectedPlan = {
    ...summary, id: 'bundle-rej', state: 'Rejected', version: 4, isStale: true, allowedActions: [],
    contentHash: 'e'.repeat(64), members: [], impact: [],
  };
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': newerPolicy,
    'GET /bundle-plans/bundle-rej': rejectedPlan,
    'GET /bundle-plans/bundle-rej/items': pageOf([]),
    'GET /bundle-plans/bundle-rej/dependencies': pageOf([]),
  });
  await page.goto('/bundle-plans/bundle-rej');
  await expect(page.getByText('bundle-rej', { exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Policy-change successor' })).toHaveCount(0);
  check();
});
