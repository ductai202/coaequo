import { expect, test } from '@playwright/test';
import { pageOf, setupApi, tenant } from './support';

const steward = { ...tenant, actorId: 'steward-a', roles: ['Steward'] };
const pin = { policyRevisionId: 'policy-r1', policyRevision: 1, policyDigest: 'a'.repeat(64), evidenceDigest: 'b'.repeat(64) };
const summary = { id: 'case-a', entityKind: 'learner', reasonCode: 'similarity_requires_review', risk: 'High', state: 'Open', caseVersion: 2, ...pin, isStale: false, allowedActions: ['Hold', 'KeepSeparate', 'SelectVerifiedLink'] };
const evidence = [
  { id: 'source-row', kind: 'SourceRecord', sourceSystem: 'LegacyTms', sourceConnectionId: 'tms-a', snapshotId: 'snapshot-a', rowNumber: 2, recordHash: 'c'.repeat(64), snapshotHash: 'd'.repeat(64), snapshotRevision: 1, entityKind: 'learner', identityDisplay: 'masked-source', isSelectable: false },
  { id: 'export-row', kind: 'TargetExportRecord', sourceSystem: 'TargetExport', snapshotId: 'snapshot-target', rowNumber: 7, entityKind: 'learner', identityDisplay: 'masked-export', isSelectable: false },
  { id: 'verified-link', kind: 'VerifiedLink', targetId: 'target-verified', targetVersion: 3, entityKind: 'learner', isSelectable: true },
  { id: 'not-verified-link', kind: 'VerifiedLink', targetId: 'target-not-selectable', entityKind: 'learner', isSelectable: false },
];
const detail = { ...summary, evidence, decisions: [] };
const payload = (action: string, reason: string, selectedEvidenceId?: string) => ({
  expectedCaseVersion: 2, ...pin, action, reason, ...(selectedEvidenceId ? { selectedEvidenceId } : {}),
});
const saved = (action: string, reason: string, selectedEvidenceId?: string) => ({
  ...detail, state: action === 'Hold' ? 'Held' : 'Resolved', caseVersion: 3, allowedActions: [],
  decisions: [{ id: 'decision-a', actorId: 'steward-a', action, reason, decidedAt: '2026-12-31T00:00:00Z', expectedCaseVersion: 2, caseVersion: 3, ...pin, selectedEvidenceId, requiresIndependentApproval: true }],
});
async function choose(page: import('@playwright/test').Page, action: string, reason: string) {
  await page.getByRole('radio', { name: action, exact: true }).check();
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill(reason);
}
async function confirm(page: import('@playwright/test').Page) {
  await page.getByRole('button', { name: 'Review decision', exact: true }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Save decision', exact: true }).click();
}

test('queue filters use bounded cursor and open the scoped case', async ({ page }) => {
  const queries: string[] = [];
  const check = await setupApi(page, {
    'GET /conflicts': req => {
      const q = new URL(req.url()).searchParams;
      queries.push(q.toString());
      return q.get('kind') === 'course' ? pageOf([]) :
        q.get('cursor') ? pageOf([{ ...summary, id: 'case-b', state: 'Held', allowedActions: ['Hold'] }]) : pageOf([summary], 'next-page');
    },
    'GET /cases/case-a': detail,
  }, steward);
  await page.goto('/conflicts');
  await expect(page.getByRole('heading', { level: 1, name: 'Conflict queue' })).toBeVisible();
  await page.getByRole('button', { name: 'Load more' }).click();
  await expect(page.getByText('case-b', { exact: true })).toBeVisible();
  expect(queries.at(-1)).toBe('cursor=next-page');
  await page.getByRole('combobox', { name: 'Record type', exact: true }).selectOption('course');
  await expect(page.getByText('No cases match these filters.', { exact: true })).toBeVisible();
  expect(queries.at(-1)).toBe('kind=course');
  await page.getByRole('combobox', { name: 'Record type', exact: true }).selectOption('');
  await page.getByRole('combobox', { name: 'Status', exact: true }).selectOption('Open');
  await expect.poll(() => queries.at(-1)).toBe('state=Open');
  await page.getByRole('link', { name: 'Review case case-a', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Conflict case' })).toBeVisible();
  await expect(page.getByText('masked-source', { exact: true })).toBeVisible();
  check();
});

for (const [action, label] of [['Hold', 'Hold for review'], ['KeepSeparate', 'Keep records separate']] as const) {
  test(action + ' records only the exact evidence-bound manual disposition', async ({ page }) => {
    const requests: unknown[] = [];
    const check = await setupApi(page, {
      'GET /cases/case-a': detail,
      'POST /cases/case-a/decisions': req => { requests.push(req.postDataJSON()); return saved(action, 'Reviewed distinct evidence'); },
    }, steward);
    await page.goto('/cases/case-a');
    await expect(page.getByText('masked-source', { exact: true })).toBeVisible();
    await expect(page.getByText('masked-export', { exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Review decision', exact: true })).toBeDisabled();
    await choose(page, label, '   ');
    await expect(page.getByRole('button', { name: 'Review decision', exact: true })).toBeDisabled();
    await choose(page, label, '  Reviewed distinct evidence  ');
    await page.getByRole('button', { name: 'Review decision', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Cancel', exact: true }).click();
    expect(requests).toEqual([]);
    await expect(page.getByRole('button', { name: 'Review decision', exact: true })).toBeFocused();
    await confirm(page);
    await expect.poll(() => requests.length).toBe(1);
    expect(requests[0]).toEqual(payload(action, 'Reviewed distinct evidence'));
    await expect(page.getByRole('heading', { name: 'Decision history' })).toBeVisible();
    await expect(page.getByText('Reviewed distinct evidence', { exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Review decision', exact: true })).toHaveCount(0);
    check();
  });
}

test('future contract only: supplied selectable verified link, mobile language preserves draft', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 900 });
  const requests: unknown[] = [];
  const check = await setupApi(page, {
    'GET /cases/case-a': detail,
    'POST /cases/case-a/decisions': req => { requests.push(req.postDataJSON()); return saved('SelectVerifiedLink', 'Verified current evidence', 'verified-link'); },
  }, steward);
  await page.goto('/cases/case-a');
  await choose(page, 'Select verified link', 'Verified current evidence');
  await expect(page.getByRole('button', { name: 'Review decision' })).toBeDisabled();
  const select = page.getByRole('combobox', { name: 'Verified evidence', exact: true });
  await expect(select.locator('option[value="not-verified-link"]')).toHaveCount(0);
  await select.selectOption('verified-link');
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Hồ sơ xung đột' })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Lý do', exact: true })).toHaveValue('Verified current evidence');
  await expect(page.getByRole('combobox', { name: 'Bằng chứng đã xác minh', exact: true })).toHaveValue('verified-link');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await page.getByRole('button', { name: 'EN', exact: true }).click();
  await confirm(page);
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual(payload('SelectVerifiedLink', 'Verified current evidence', 'verified-link'));
  check();
});

test('no action is offered for readers, stale cases, unsupported links or resolved cases', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /cases/case-a': detail,
  }, { ...tenant, roles: ['Auditor'] });
  await page.goto('/cases/case-a');
  await expect(page.getByText('masked-source', { exact: true })).toBeVisible();
  await expect(page.getByRole('radio')).toHaveCount(0);
  check();
});
test('stale, resolved and unsupported selectable evidence fail closed', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /cases/stale': { ...detail, id: 'stale', isStale: true },
    'GET /cases/resolved': { ...detail, id: 'resolved', state: 'Resolved' },
    'GET /cases/no-proof': { ...detail, id: 'no-proof', evidence: evidence.filter(e => e.id !== 'verified-link'), allowedActions: ['SelectVerifiedLink', 'Hold'] },
  }, steward);
  await page.goto('/cases/stale');
  await expect(page.getByText('This case or its evidence is out of date. Review current evidence before a decision.', { exact: true })).toBeVisible();
  await expect(page.getByRole('radio')).toHaveCount(0);
  await page.goto('/cases/resolved');
  await expect(page.getByText('masked-source', { exact: true })).toBeVisible();
  await expect(page.getByRole('radio')).toHaveCount(0);
  await page.goto('/cases/no-proof');
  await expect(page.getByRole('radio', { name: 'Hold for review' })).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Select verified link' })).toHaveCount(0);
  check();
});

test('conflict response requires explicit reload and fresh selection; no auto retry', async ({ page }) => {
  let reads = 0, posts = 0;
  const check = await setupApi(page, {
    'GET /cases/case-a': () => { reads++; return reads === 1 ? detail : { ...detail, caseVersion: 3, evidenceDigest: 'f'.repeat(64) }; },
    'POST /cases/case-a/decisions': () => { posts++; return { status: 409, body: { code: 'conflict_evidence_changed' } }; },
  }, steward);
  await page.goto('/cases/case-a');
  await choose(page, 'Hold for review', 'Stale evidence draft');
  await confirm(page);
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByRole('radio')).toHaveCount(0);
  expect(posts).toBe(1); expect(reads).toBe(1);
  await page.getByRole('button', { name: 'Refresh', exact: true }).click();
  await expect(page.getByRole('radio', { name: 'Hold for review' })).not.toBeChecked();
  await expect(page.getByRole('textbox', { name: 'Reason', exact: true })).toHaveValue('');
  await expect(page.getByRole('button', { name: 'Review decision' })).toBeDisabled();
  expect(posts).toBe(1); expect(reads).toBe(2);
  check();
});

test('revoked decision access scrubs the previously rendered evidence; no retry', async ({ page }) => {
  let posts = 0;
  const check = await setupApi(page, {
    'GET /cases/case-a': detail,
    'POST /cases/case-a/decisions': () => { posts++; return { status: 403, body: { code: 'scope_denied', detail: 'sensitive-server-text' } }; },
  }, steward);
  await page.goto('/cases/case-a');
  await choose(page, 'Hold for review', 'Sensitive draft');
  await confirm(page);
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByText('masked-source', { exact: true })).toHaveCount(0);
  await expect(page.getByText('sensitive-server-text', { exact: false })).toHaveCount(0);
  await expect(page.getByRole('radio')).toHaveCount(0);
  expect(posts).toBe(1);
  check();
});

test('platform cannot open business case route and foreign cases do not reveal evidence', async ({ page }) => {
  const check = await setupApi(page, {}, { ...tenant, tenantId: null, platform: true, roles: ['PlatformAdmin'] });
  await page.goto('/cases/case-a');
  await expect(page).toHaveURL(/\/denied$/);
  await expect(page.getByText('masked-source', { exact: true })).toHaveCount(0);
  check();
});
test('foreign case is neutral 404 with no server detail', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /cases/foreign': { status: 404, body: { code: 'conflict_case_not_found', detail: 'foreign-sensitive-record' } },
  }, steward);
  await page.goto('/cases/foreign');
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByText('foreign-sensitive-record', { exact: false })).toHaveCount(0);
  await expect(page.getByRole('radio')).toHaveCount(0);
  check();
});


test('actual T03 server withholds link action even if evidence includes a link; hold remains available', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /cases/case-a': { ...detail, allowedActions: ['Hold', 'KeepSeparate'] },
  }, steward);
  await page.goto('/cases/case-a');
  await expect(page.getByRole('radio', { name: 'Hold for review' })).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Keep records separate' })).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Select verified link' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /merge|deactivate|approve|start run|investigate/i })).toHaveCount(0);
  check();
});
test('keyboard form and modal support return focus and 200 percent zoom', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 1000 });
  const check = await setupApi(page, { 'GET /cases/case-a': detail }, steward);
  await page.goto('/cases/case-a');
  await expect(page.getByRole('heading', { name: 'Conflict case', level: 1 })).toBeFocused();
  await page.evaluate(() => document.body.style.zoom = '2');
  const choice = page.getByRole('radio', { name: 'Hold for review' });
  await choice.focus();
  await page.keyboard.press('Space');
  await expect(choice).toBeChecked();
  await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Keyboard review');
  const review = page.getByRole('button', { name: 'Review decision' });
  await review.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).not.toBeVisible();
  await expect(review).toBeFocused();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  check();
});

test('merge candidate records an evidence-bound hold only; English/Vietnamese draft and receipt stay explicit', async ({ page }) => {
  const requests: unknown[] = [];
  const candidateEvidence = [evidence[0], { ...evidence[0], id: 'source-row-2', sourceSystem: 'LegacyLms', sourceConnectionId: 'lms-a', snapshotId: 'snapshot-b', identityDisplay: 'masked-other' }];
  const candidateActions = ['Hold', 'KeepSeparate', 'MergeCandidate'];
  const candidateDetail = { ...detail, risk: 'Review', evidence: candidateEvidence, allowedActions: candidateActions };
  const check = await setupApi(page, {
    'GET /cases/case-a': candidateDetail,
    'POST /cases/case-a/decisions': req => {
      requests.push(req.postDataJSON());
      return { ...saved('MergeCandidate', 'Record evidence only'), state: 'Held', allowedActions: candidateActions, evidence: candidateEvidence };
    },
  }, steward);
  await page.goto('/cases/case-a');
  await choose(page, 'Record possible duplicate (hold only)', 'Record evidence only');
  await expect(page.getByRole('radio', { name: 'Hold for review', exact: true })).toBeVisible();
  await expect(page.locator('form').getByText('The case stays held. This is evidence only, not a merge decision or authorization to migrate.', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByRole('radio', { name: 'Ghi nhận nghi vấn trùng hồ sơ (tiếp tục giữ lại)', exact: true })).toBeChecked();
  await expect(page.locator('form').getByText('Vụ việc vẫn được giữ lại. Đây chỉ là bằng chứng, không phải quyết định gộp hoặc quyền thực hiện di chuyển.', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'EN', exact: true }).click();
  await expect(page.getByRole('textbox', { name: 'Reason', exact: true })).toHaveValue('Record evidence only');
  await page.getByRole('button', { name: 'Review decision', exact: true }).click();
  await expect(page.getByRole('dialog').getByText('The case stays held. This is evidence only, not a merge decision or authorization to migrate.', { exact: true })).toBeVisible();
  await page.getByRole('dialog').getByRole('button', { name: 'Save decision', exact: true }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual(payload('MergeCandidate', 'Record evidence only'));
  await expect(page.getByRole('heading', { name: 'Record possible duplicate (hold only)', exact: true })).toBeVisible();
  await expect(page.getByText('Record evidence only', { exact: true })).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Hold for review', exact: true })).toBeVisible();
  check();
});
