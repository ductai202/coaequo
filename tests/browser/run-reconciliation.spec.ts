
import { expect, test } from '@playwright/test';
import { setupApi, tenant } from './support';

test('unknown writes stay visible and never offer a blind retry', async ({ page }) => {
  const plan = { id: 'plan-1', state: 'Paused', version: 5, total: 10, contentHash: 'digest', allowedActions: ['cancel'] };
  const check = await setupApi(page, {
    'GET /plans/plan-1': plan,
    'GET /plans/plan-1/run': { plan, counts: { pending: 2, sending: 0, applied: 7, unknown: 1, rejected: 0, held: 0, duplicate: 0, unchanged: 0 },
      items: [{ id: 'item-1', sourceRow: 9, state: 'Unknown', reason: 'LookupInconclusive' }] },
    'GET /plans/plan-1/reconciliation': { planId: 'plan-1', state: 'Incomplete', matched: 7, missing: 0, changed: 1, duplicates: 0, unknown: 1, held: 0, total: 10,
      items: [{ sourceRow: 9, targetId: 'target-record-1', state: 'Unknown', reason: 'LookupInconclusive' }] },
  }, { ...tenant, roles: ['Operator'] });
  await page.goto('/plans/plan-1/run');
  await expect(page.getByText('The destination may have applied this change.', { exact: false })).toBeVisible();
  await expect(page.getByRole('button', { name: /retry|resume|start/i })).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Request renewal for remaining work' })).toHaveCount(0);
  await expect(page.getByText('LookupInconclusive')).toBeVisible();
  await page.getByRole('link', { name: 'Reconciliation', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Reconciliation' })).toBeVisible();
  await expect(page.getByText('LookupInconclusive')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Create child draft' })).toHaveCount(0);
  check();
});



test('only server-eligible held records can be selected for an independently validated child draft', async ({ page }) => {
  const plan = { id: 'plan-2', snapshotId: 'snapshot-2', mappingId: 'mapping-2', mappingVersion: 1, targetConnectionId: 'target-2', eligible: 0, held: 1, unchanged: 0, state: 'NeedsReconciliation', version: 6, total: 2, contentHash: 'root-digest', allowedActions: ['child-plans'] };
  const check = await setupApi(page, {
    'GET /plans/plan-2/run': { plan, counts: { pending: 0, sending: 0, applied: 0, unknown: 1, rejected: 0, held: 1, duplicate: 0, unchanged: 0 },
      items: [
        { id: 'hold-item', sourceRow: 12, state: 'Held', reason: 'MappingRejected', allowedActions: ['child-plans'] },
        { id: 'unknown-item', sourceRow: 13, state: 'Unknown', reason: 'LookupInconclusive', allowedActions: ['child-plans'] },
      ] },
    'POST /plans/plan-2/child-plans': request => {
      expect(request.postDataJSON()).toEqual({ expectedVersion: 6, itemIds: ['hold-item'], reason: 'Create a new checked scope.' });
      return { id: 'child-1' };
    },
    'GET /plans/child-1': { ...plan, id: 'child-1', state: 'Draft', total: 1, allowedActions: ['validate'], contentHash: null },
  });
  await page.goto('/plans/plan-2/run');
  await expect(page.getByRole('checkbox')).toHaveCount(1);
  await expect(page.getByRole('row').filter({ hasText: 'LookupInconclusive' }).getByRole('checkbox')).toHaveCount(0);
  await page.getByRole('checkbox').check();
  await page.getByRole('button', { name: 'Create child draft' }).click();
  const dialog = page.getByRole('dialog', { name: 'Create child draft' });
  await dialog.getByLabel('Reason').fill('Create a new checked scope.');
  await dialog.getByRole('button', { name: 'Confirm' }).click();
  await expect(page).toHaveURL(/\/plans\/child-1$/);
  await expect(page.getByRole('button', { name: 'Start approved run' })).toHaveCount(0);
  check();
});


test('paused renewal links to plan, and resume uses renewed version only after server allows it', async ({ page }) => {
  const paused = { id: 'renew-run', state: 'Paused', version: 11, total: 10, contentHash: 'digest',
    snapshotId: 'snap', mappingId: 'map', mappingVersion: 1, targetConnectionId: 'target', eligible: 10, held: 0, unchanged: 0, duplicate: 0, rejected: 0,
    approvalId: 'old-approval', allowedActions: ['approval-requests'] };
  let plan = paused;
  let resumes = 0;
  const counts = { pending: 3, sending: 0, applied: 7, unknown: 0, rejected: 0, held: 0, duplicate: 0, unchanged: 0 };
  const check = await setupApi(page, {
    'GET /plans/renew-run/run': () => ({ plan, counts, items: [] }),
    'GET /plans/renew-run': () => plan,
    'POST /plans/renew-run/resume': request => {
      resumes++;
      expect(request.postDataJSON()).toEqual({ expectedVersion: 13, reason: 'Resume pending work only' });
      plan = { ...paused, version: 14, state: 'Running', approvalId: 'renewed-approval', allowedActions: ['pause'] };
      return { items: [], nextCursor: null };
    }
  }, { ...tenant, roles: ['Operator'] });
  await page.goto('/plans/renew-run/run');
  await expect(page.getByRole('link', { name: 'Request renewal for remaining work' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Resume eligible work' })).toHaveCount(0);
  await page.getByRole('link', { name: 'Request renewal for remaining work' }).click();
  await expect(page.getByRole('button', { name: 'Request renewal for remaining work' })).toBeVisible();
  plan = { ...paused, version: 12, approvalId: 'renewed-approval', allowedActions: [] };
  await page.getByRole('link', { name: 'Open run' }).click();
  await expect(page.getByRole('link', { name: 'Request renewal for remaining work' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Resume eligible work' })).toHaveCount(0);
  plan = { ...paused, version: 13, approvalId: 'renewed-approval', allowedActions: ['resume'] };
  await page.getByRole('button', { name: 'Refresh' }).click();
  await page.getByRole('button', { name: 'Resume eligible work' }).click();
  const dialog = page.getByRole('dialog', { name: 'Resume eligible work' });
  await dialog.getByLabel('Reason').fill('Resume pending work only');
  await dialog.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('Running', { exact: true })).toBeVisible();
  expect(resumes).toBe(1);
  check();
});
