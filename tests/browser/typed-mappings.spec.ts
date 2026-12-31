import { expect, test } from '@playwright/test';
import { setupApi, tenant } from './support';

const policy = { revisionId: 'policy-current', revision: 4, digest: 'a'.repeat(64) };
const snapshot = { id: 'typed-snapshot', datasetId: 'typed-dataset', status: 'Sealed', revision: 2, read: 3, accepted: 3, rejected: 0, sourceSystem: 'LegacyTms', entityKind: 'course', sourceConnectionId: 'tms-source', sha256: 'b'.repeat(64) };
const profile = { snapshot, complete: true, fields: [], rejections: [] };
const title = { targetField: 'title', dataType: 'Text', required: true, status: 'Required', suggestion: { kind: 'Exact', sourceField: 'title', evidence: ['Rule: canonical course title'], pipeline: [{ op: 'copy', source: 'title' }, { op: 'trim' }] } };
const code = { targetField: 'courseCode', dataType: 'Text', required: true, status: 'Required', suggestion: { kind: 'Exact', sourceField: 'course_code', evidence: ['Rule: canonical course identity'], pipeline: [{ op: 'copy', source: 'course_code' }, { op: 'trim' }, { op: 'normalizeCase', mode: 'upper' }] } };
const revisionField = { ...code, targetField: 'courseRevision', suggestion: { ...code.suggestion, sourceField: 'course_revision', pipeline: [{ op: 'copy', source: 'course_revision' }, { op: 'trim' }, { op: 'normalizeCase', mode: 'upper' }] } };
const map = { id: 'map-typed', name: 'Course mapping', snapshotId: snapshot.id, snapshotHash: snapshot.sha256, snapshotRevision: 2, schemaVersion: 1, schemaDigest: 'c'.repeat(64), parserVersion: 1, sourceConnectionId: 'tms-source', sourceSystem: 'LegacyTms', entityKind: 'course', projectionRevision: 'typed-csv-v1', policy, revision: 1, publishedVersion: null, status: 'Draft', hash: null, sourceFields: [{ name: 'title', kind: 'Text', ordinal: 1 }, { name: 'course_code', kind: 'Text', ordinal: 2 }, { name: 'course_revision', kind: 'Text', ordinal: 3 }], fields: [title, code, revisionField], allowedActions: ['decisions'] };
const accepted = { ...map, revision: 2, fields: [{ ...title, decision: 'Accept', reason: 'Reviewed canonical title', pipeline: title.suggestion.pipeline, status: 'Checked' }, { ...code, decision: 'Accept', reason: 'Checked canonical identity', pipeline: code.suggestion.pipeline, status: 'Checked' }, { ...revisionField, decision: 'Accept', reason: 'Checked revision', pipeline: revisionField.suggestion.pipeline, status: 'Checked' }], allowedActions: ['decisions', 'publish'] };
const published = { ...accepted, revision: 3, publishedVersion: 3, status: 'Published', hash: 'e'.repeat(64), allowedActions: [] };

test('sealed LegacyTms profile offers typed mapping only with current policy; create posts exact policy pin', async ({ page }) => {
  const requests: unknown[] = [];
  const check = await setupApi(page, {
    'GET /snapshots/typed-snapshot/profile': profile,
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings': [],
    'POST /typed-mappings': req => { requests.push(req.postDataJSON()); return map; },
    'GET /typed-mappings/map-typed': map,
  });
  await page.goto('/snapshots/typed-snapshot/profile');
  await expect(page.getByRole('link', { name: 'Create typed mapping' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Create mapping', exact: true })).toHaveCount(0);
  await page.getByRole('link', { name: 'Create typed mapping' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Typed mappings' })).toBeVisible();
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Course mapping');
  await page.getByRole('button', { name: 'Create typed mapping', exact: true }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual({ snapshotId: snapshot.id, name: 'Course mapping', expectedPolicy: policy });
  await expect(page).toHaveURL(/\/typed-mappings\/map-typed$/);
  await expect(page.getByText('Course mapping', { exact: true })).toBeVisible();
  check();
});

test('LMS, target export and incomplete sources remain evidence-only or unavailable with no mapping writes', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /snapshots/lms/profile': { ...profile, snapshot: { ...snapshot, id: 'lms', sourceSystem: 'LegacyLms' } },
    'GET /snapshots/target/profile': { ...profile, snapshot: { ...snapshot, id: 'target', sourceSystem: 'TargetExport' } },
    'GET /snapshots/partial/profile': { ...profile, snapshot: { ...snapshot, id: 'partial', sourceSystem: 'LegacyTms', entityKind: null } },
  });
  for (const id of ['lms', 'target', 'partial']) {
    await page.goto('/snapshots/'+id+'/profile');
    await expect(page.getByRole('heading', { level: 1, name: 'Data profile' })).toBeVisible();
    await expect(page.getByText(id, { exact: true })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Create typed mapping' })).toHaveCount(0);
    await expect(page.getByRole('link', { name: 'Create mapping', exact: true })).toHaveCount(0);
  }
  check();
});

test('missing business policy disables create even for directly opened typed mapping route', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /snapshots/typed-snapshot/profile': profile,
    'GET /typed-mappings/policy': { status: 404, body: { code: 'business_policy_required' } },
    'GET /typed-mappings': [],
  });
  await page.goto('/typed-mappings?snapshotId=typed-snapshot');
  await expect(page.getByText('A current business policy is required before creating or changing a typed mapping.', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Create typed mapping' })).toHaveCount(0);
  check();
});

test('typed mapping pagination uses server array and after id without touching legacy routes', async ({ page }) => {
  const requests: URL[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings': req => {
      const url = new URL(req.url()); requests.push(url);
      return url.searchParams.has('after') ? [{ ...map, id: 'map-next', name: 'Next page' }] :
        Array.from({ length: 50 }, (_, i) => ({ ...map, id: 'map-'+i, name: 'Mapping '+i }));
    },
  });
  await page.goto('/typed-mappings');
  await expect(page.getByRole('link', { name: 'Mapping 49' })).toBeVisible();
  await page.getByRole('button', { name: 'Load more' }).click();
  await expect(page.getByRole('link', { name: 'Next page' })).toBeVisible();
  expect(requests.map(x => [x.searchParams.get('limit'), x.searchParams.get('after')])).toEqual([['50', null], ['50', 'map-49']]);
  check();
});

test('deterministic evidence preview and Accept send exact decision without pipeline then publish with server pin', async ({ page }) => {
  const decisions: unknown[] = [], publications: unknown[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings/map-typed': map,
    'GET /typed-mappings/map-typed/versions/1/fields/title/preview': { targetField: 'title', sampleCount: 3, ready: 2, held: 1, problemCounts: [{ code: 'required_value_unavailable', count: 1 }], coverage: 'BoundedSample' },
    'POST /typed-mappings/map-typed/decisions': req => { decisions.push(req.postDataJSON()); return accepted; },
    'POST /typed-mappings/map-typed/publish': req => { publications.push(req.postDataJSON()); return published; },
  });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await expect(page.getByText('Rule: canonical course title', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Check bounded sample' }).click();
  await expect(page.getByText('Bounded sample only', { exact: true })).toBeVisible();
  await expect(page.getByText(/required_value_unavailable: 1/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save decision' })).toBeDisabled();
  await page.getByRole('combobox', { name: 'Decision', exact: true }).selectOption('Accept');
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('  Reviewed canonical title  ');
  await page.getByRole('button', { name: 'Save decision' }).click();
  await expect.poll(() => decisions.length).toBe(1);
  expect(decisions[0]).toEqual({ targetField: 'title', decision: 'Accept', expectedVersion: 1, reason: 'Reviewed canonical title' });
  await page.getByRole('button', { name: 'Publish typed mapping' }).click();
  await page.getByRole('dialog').getByRole('textbox', { name: 'Reason', exact: true }).fill('Required fields reviewed');
  await page.getByRole('dialog').getByRole('button', { name: 'Confirm', exact: true }).click();
  await expect.poll(() => publications.length).toBe(1);
  expect(publications[0]).toEqual({ expectedVersion: 2, expectedPolicy: policy, reason: 'Required fields reviewed' });
  await expect(page.getByText('Published', { exact: true })).toBeVisible();
  await expect(page.getByText('Published mapping is not migration approval.', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save decision' })).toHaveCount(0);
  await expect(page.getByRole('link', { name: /create plan|new plan|start run/i })).toHaveCount(0);
  check();
});

test('stale policy disables editing and publish despite previously advertised actions', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': { ...policy, revision: 5, revisionId: 'policy-new', digest: 'd'.repeat(64) },
    'GET /typed-mappings/map-typed': accepted,
  });
  await page.goto('/typed-mappings/map-typed');
  await expect(page.getByText('This mapping is pinned to an older policy. Review the current policy before preparing a new mapping.', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: /title.*Checked/ }).click();
  await expect(page.getByRole('button', { name: 'Save decision' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Publish typed mapping' })).toHaveCount(0);
  check();
});

test('typed mapping decision stale response locks editing, clears draft and requires explicit refresh', async ({ page }) => {
  let reads = 0, posts = 0;
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings/map-typed': () => { reads++; return reads === 1 ? map : { ...map, revision: 2 }; },
    'POST /typed-mappings/map-typed/decisions': () => { posts++; return { status: 409, body: { code: 'mapping_revision_conflict' } }; },
  });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await page.getByRole('combobox', { name: 'Decision', exact: true }).selectOption('Defer');
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Needs further evidence');
  await page.getByRole('button', { name: 'Save decision' }).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save decision' })).toHaveCount(0);
  expect(posts).toBe(1); expect(reads).toBe(1);
  await page.getByRole('button', { name: 'Refresh', exact: true }).click();
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await expect(page.getByRole('textbox', { name: 'Reason', exact: true })).toHaveValue('');
  expect(posts).toBe(1); expect(reads).toBe(2);
  check();
});

test('reader cannot change mapping or publish despite advertised actions', async ({ page }) => {
  const check = await setupApi(page, { 'GET /typed-mappings/map-typed': accepted }, { ...tenant, roles: ['Auditor'], allowedActions: [] });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Checked/ }).click();
  await expect(page.getByText('Rule: canonical course title', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save decision' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Publish typed mapping' })).toHaveCount(0);
  check();
});
test('revoked typed mapping command clears all mapping payload and does not display server details', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings/map-typed': map,
    'POST /typed-mappings/map-typed/decisions': { status: 403, body: { code: 'engineer_role_revoked', detail: 'foreign secret response' } },
  });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await page.getByRole('combobox', { name: 'Decision', exact: true }).selectOption('Reject');
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Cannot verify');
  await page.getByRole('button', { name: 'Save decision' }).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByText('Course mapping', { exact: true })).toHaveCount(0);
  await expect(page.getByText('Rule: canonical course title', { exact: true })).toHaveCount(0);
  await expect(page.getByText('foreign secret response')).toHaveCount(0);
  check();
});

test('typed mapping draft and field selection survive EN/VI at phone width', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 900 });
  const check = await setupApi(page, { 'GET /typed-mappings/policy': policy, 'GET /typed-mappings/map-typed': map });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await page.getByRole('combobox', { name: 'Decision', exact: true }).selectOption('Defer');
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Needs more evidence');
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Ánh xạ có kiểu' })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Lý do', exact: true })).toHaveValue('Needs more evidence');
  await expect(page.getByRole('combobox', { name: 'Quyết định', exact: true })).toHaveValue('Defer');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  check();
});


test('Change can only submit the exact canonical rule, not an arbitrary source or transform', async ({ page }) => {
  const requests: unknown[] = [];
  const check = await setupApi(page, {
    'GET /typed-mappings/policy': policy,
    'GET /typed-mappings/map-typed': map,
    'POST /typed-mappings/map-typed/decisions': req => { requests.push(req.postDataJSON()); return accepted; },
  });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await page.getByRole('combobox', { name: 'Decision', exact: true }).selectOption('Change');
  await expect(page.getByRole('combobox', { name: 'Source field', exact: true })).toHaveCount(0);
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Explicitly reviewed canonical rule');
  await page.getByRole('button', { name: 'Save decision' }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual({ targetField: 'title', decision: 'Change', expectedVersion: 1, reason: 'Explicitly reviewed canonical rule', pipeline: title.suggestion.pipeline });
  check();
});
test('missing current policy on profile prevents typed mapping CTA; legacy UI stays distinct', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /snapshots/typed-snapshot/profile': profile,
    'GET /typed-mappings/policy': { status: 404, body: { code: 'business_policy_required' } },
  });
  await page.goto('/snapshots/typed-snapshot/profile');
  await expect(page.getByText('A current business policy is required before creating or changing a typed mapping.', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Create typed mapping' })).toHaveCount(0);
  check();
});


test('cross-entity fields and noncanonical suggestions never offer a writeable transformation', async ({ page }) => {
  const unsafeTitle = { ...title, suggestion: { ...title.suggestion, pipeline: [{ op: 'constant', value: 'arbitrary' }] } };
  const check = await setupApi(page, { 'GET /typed-mappings/policy': policy, 'GET /typed-mappings/map-typed': { ...map, fields: [unsafeTitle, { ...code, targetField: 'sourceVersion' }, { ...code, targetField: 'legalName' }] } });
  await page.goto('/typed-mappings/map-typed');
  await page.getByRole('button', { name: /title.*Required/ }).click();
  await expect(page.getByRole('button', { name: /sourceVersion|legalName/ })).toHaveCount(0);
  await expect(page.getByRole('combobox', { name: 'Decision' }).locator('option[value="Accept"]')).toHaveCount(0);
  await expect(page.getByRole('combobox', { name: 'Decision' }).locator('option[value="Change"]')).toHaveCount(0);
  await expect(page.getByText('No verified canonical rule is available for this field. Reject or defer instead of inventing a transformation.', { exact: true })).toBeVisible();
  check();
});
test('platform is denied direct typed mapping routes without tenant API reads', async ({ page }) => {
  const check = await setupApi(page, {}, { ...tenant, tenantId: null, roles: ['PlatformAdmin'], platform: true });
  await page.goto('/typed-mappings/map-typed');
  await expect(page).toHaveURL(/\/denied$/);
  check();
});
