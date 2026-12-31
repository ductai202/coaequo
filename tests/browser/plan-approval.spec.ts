
import { expect, test } from '@playwright/test';
import { setupApi, tenant } from './support';

const approval = {
  id: 'review-1', planId: 'plan-1', state: 'Pending', version: 2, contentHash: 'exact-manifest-digest',
  requesterId: 'actor-engineer', requesterName: 'Synthetic Engineer', reason: 'Ready for review', held: 2,
  snapshotId: 'snapshot-1', mappingVersion: 3, policyVersion: 1, targetConnectionId: 'target-a',
  expiresAt: '2099-01-01T00:00:00Z', allowedActions: ['approve', 'reject'],
};

test('shows exact scope, then records an independent decision without starting a run', async ({ page }) => {
  let state = approval;
  const check = await setupApi(page, {
    'GET /approvals/review-1': () => state,
    'POST /approvals/review-1/decision': request => {
      expect(request.postDataJSON()).toEqual({ expectedVersion: 2, decision: 'approve', reason: 'Reviewed exact scope and exclusions' });
      state = { ...approval, allowedActions: [], state: 'Approved', version: 3 };
      return state;
    }
  }, { ...tenant, actorId: 'actor-approver', roles: ['Approver'] });
  await page.goto('/approvals/review-1');
  await expect(page.getByText('exact-manifest-digest')).toBeVisible();
  await expect(page.getByText('Held and excluded', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Approve exact scope' }).click();
  const confirmation = page.getByRole('dialog', { name: 'Approve exact scope' });
  await expect(confirmation).toBeVisible();
  await expect(confirmation.getByRole('button', { name: 'Confirm' })).toBeDisabled();
  await confirmation.getByLabel('Reason', { exact: true }).fill('Reviewed exact scope and exclusions');
  await confirmation.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('Approved', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Start approved run' })).toHaveCount(0);
  check();
});

test('requester and stale scope do not expose approve controls', async ({ page }) => {
  const check = await setupApi(page, { 'GET /approvals/review-1': approval });
  await page.goto('/approvals/review-1');
  await expect(page.getByText('exact-manifest-digest')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Approve exact scope' })).toHaveCount(0);
  check();
  await page.unrouteAll();
  const checkStale = await setupApi(page, { 'GET /approvals/review-1': { ...approval, state: 'Stale', allowedActions: [] } },
    { ...tenant, actorId: 'actor-approver', roles: ['Approver'] });
  await page.reload();
  await expect(page.getByText('Stale', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Approve exact scope' })).toHaveCount(0);
  checkStale();
});


test('requests renewal for paused scope, then shows prior decision and remaining counts without starting or resuming', async ({ page }) => {
  const paused = { id: 'plan-renew', state: 'Paused', version: 11, snapshotId: 'snapshot-1', mappingId: 'mapping-1', mappingVersion: 3,
    targetConnectionId: 'target-a', policyVersion: 1, contentHash: 'exact-manifest-digest', total: 10, eligible: 10, held: 0,
    unchanged: 0, duplicate: 0, rejected: 0, approvalId: 'review-old', allowedActions: ['approval-requests'] };
  const renewed = { ...approval, id: 'review-renew', planId: paused.id, version: 1, supersedesApprovalId: 'review-old',
    alreadyApplied: 7, remainingPending: 3, allowedActions: [] };
  let requests = 0;
  const check = await setupApi(page, {
    'GET /plans/plan-renew': paused,
    'POST /plans/plan-renew/approval-requests': request => {
      requests++;
      expect(request.postDataJSON()).toEqual({ expectedVersion: 11, reason: 'Renew authorization for pending records' });
      return renewed;
    },
    'GET /approvals/review-renew': renewed
  });
  await page.goto('/plans/plan-renew');
  await expect(page.getByRole('button', { name: 'Request renewal for remaining work' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Request approval', exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: 'Request renewal for remaining work' }).click();
  const dialog = page.getByRole('dialog', { name: 'Request renewal for remaining work' });
  await dialog.getByLabel('Reason').fill('Renew authorization for pending records');
  await dialog.getByRole('button', { name: 'Confirm' }).click();
  await expect(page).toHaveURL(/\/approvals\/review-renew$/);
  await expect(page.getByRole('heading', { name: 'Approval renewal' })).toBeVisible();
  await expect(page.getByText('Already applied', { exact: true })).toBeVisible();
  await expect(page.getByText('Remaining pending', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'review-old' })).toHaveAttribute('href', '/approvals/review-old');
  await expect(page.getByText('exact-manifest-digest')).toBeVisible();
  await expect(page.getByRole('button', { name: /approve|resume|start/i })).toHaveCount(0);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Phê duyệt lại' })).toBeVisible();
  await expect(page.getByText('Đã áp dụng', { exact: true })).toBeVisible();
  await expect(page.getByText('Còn chờ xử lý', { exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  expect(requests).toBe(1);
  check();
});

test('renewal decision only returns to fresh paused plan; pending consent never auto-resumes', async ({ page }) => {
  const pending = { ...approval, id: 'review-renew', planId: 'plan-renew', version: 1, supersedesApprovalId: 'review-old',
    alreadyApplied: 7, remainingPending: 3 };
  let state = pending;
  let planReads = 0;
  const check = await setupApi(page, {
    'GET /approvals/review-renew': () => state,
    'POST /approvals/review-renew/decision': request => {
      expect(request.postDataJSON()).toEqual({ expectedVersion: 1, decision: 'approve', reason: 'Verified pending scope' });
      state = { ...pending, state: 'Approved', version: 2, allowedActions: [] };
      return state;
    },
    'GET /plans/plan-renew': () => {
      planReads++;
      return { id: 'plan-renew', state: 'Paused', version: 13, snapshotId: 'snapshot-1', mappingId: 'mapping-1', mappingVersion: 3,
        targetConnectionId: 'target-a', policyVersion: 1, contentHash: pending.contentHash, total: 10, eligible: 10, held: 0,
        unchanged: 0, duplicate: 0, rejected: 0, approvalId: 'review-renew', allowedActions: [] };
    }
  }, { ...tenant, actorId: 'actor-approver', roles: ['Approver'] });
  await page.goto('/approvals/review-renew');
  await expect(page.getByText('Already applied', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Approve renewal' }).click();
  const dialog = page.getByRole('dialog', { name: 'Approve renewal' });
  await dialog.getByLabel('Reason').fill('Verified pending scope');
  await dialog.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('Approved', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /resume|start/i })).toHaveCount(0);
  await page.getByRole('link', { name: 'Return to plan' }).click();
  await expect(page.getByText('Paused', { exact: true })).toBeVisible();
  expect(planReads).toBe(1);
  check();
});


test('rejected or expired renewal cannot approve or resume through its historic receipt', async ({ page }) => {
  let status = 'Rejected';
  const check = await setupApi(page, {
    'GET /approvals/review-renew': () => ({ ...approval, id: 'review-renew', planId: 'plan-renew',
      supersedesApprovalId: 'review-old', alreadyApplied: 7, remainingPending: 3,
      state: status, decisionReason: 'Scope must be checked independently', allowedActions: [] })
  }, { ...tenant, actorId: 'actor-approver', roles: ['Approver'] });
  await page.goto('/approvals/review-renew');
  await expect(page.getByText('Rejected', { exact: true })).toBeVisible();
  await expect(page.getByText('Scope must be checked independently')).toBeVisible();
  await expect(page.getByRole('button', { name: /approve renewal|request renewal|resume|start/i })).toHaveCount(0);
  status = 'Expired';
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.getByText('Expired', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /approve renewal|request renewal|resume|start/i })).toHaveCount(0);
  check();
});