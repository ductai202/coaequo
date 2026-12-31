
import { expect, test } from '@playwright/test';
import { pageOf, setupApi, tenant } from './support';

test('registers a configured destination without accepting a URL or credentials', async ({ page }) => {
  let rows: unknown[] = [];
  const check = await setupApi(page, {
    'GET /connections': () => pageOf(rows),
    'POST /connections': request => {
      expect(request.postDataJSON()).toEqual({ name: 'Demo secondary target', kind: 'LearnerSimulator', targetNamespace: 'secondary' });
      const row = { ...request.postDataJSON(), id: 'connection-1', status: 'Ready', version: 1 };
      rows = [row];
      return row;
    },
  });
  await page.goto('/connections');
  await expect(page.getByText('No connections registered.')).toBeVisible();
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Demo secondary target');
  await page.getByRole('combobox', { name: 'Adapter', exact: true }).selectOption('LearnerSimulator');
  await page.getByRole('combobox', { name: 'Destination', exact: true }).selectOption('secondary');
  await page.getByRole('button', { name: 'Register connection', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Connections' })).toContainText('Demo secondary target');
  await expect(page.locator('input[type=url],input[type=password]')).toHaveCount(0);
  check();
});

test('approval queue renders server records and requests only an opaque next page', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /approvals': request => {
      const cursor = new URL(request.url()).searchParams.get('cursor');
      const item = { planId: 'plan-1', state: 'Pending', requesterName: 'Synthetic Engineer', expiresAt: '2099-01-01T00:00:00Z' };
      return cursor === 'next-page' ? pageOf([{ ...item, id: 'review-next-page' }]) : pageOf([{ ...item, id: 'review-first-page' }], 'next-page');
    },
  });
  await page.goto('/approvals');
  await expect(page.getByRole('link', { name: 'review-first-page' })).toBeVisible();
  await page.getByRole('button', { name: 'Load more' }).click();
  await expect(page.getByRole('link', { name: 'review-next-page' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'review-first-page' })).toBeVisible();
  check();
});

test('member changes use the permitted roles and current revision; self is read-only', async ({ page }) => {
  const viewer = { ...tenant, actorId: 'actor-admin', roles: ['TenantAdmin'] };
  const other = { id: 'member-auditor', displayName: 'Synthetic Auditor', roles: ['Auditor'], enabled: true, version: 4, allowedActions: ['role-changes'], assignableRoles: ['Auditor','Engineer'] };
  let changed = false;
  const check = await setupApi(page, {
    'GET /members': () => pageOf([{ ...other, id: viewer.actorId, displayName: 'Synthetic Admin' }, { ...other, roles: changed ? ['Auditor','Engineer'] : ['Auditor'] }]),
    'POST /members/member-auditor/role-changes': request => {
      expect(request.postDataJSON()).toEqual({ roles: ['Auditor','Engineer'], enabled: true, expectedVersion: 4, reason: 'Synthetic team change' });
      changed = true;
      return { ...other, roles: ['Auditor','Engineer'], version: 5 };
    },
  }, viewer);
  await page.goto('/members');
  await expect(page.getByRole('row').filter({ hasText: 'Synthetic Admin' }).getByRole('button')).toHaveCount(0);
  await page.getByRole('row').filter({ hasText: 'Synthetic Auditor' }).getByRole('button', { name: 'Change roles' }).click();
  await page.getByRole('checkbox', { name: 'Engineer' }).check();
  await page.getByRole('textbox', { name: 'Reason' }).fill('Synthetic team change');
  await page.getByRole('button', { name: 'Change roles', exact: true }).last().click();
  await expect(page.getByRole('row').filter({ hasText: 'Synthetic Auditor' })).toContainText('Auditor, Engineer');
  check();
});

test('audit trace keeps the original approval reference while changing the inspected field', async ({ page }) => {
  const trace = { targetConnectionId: 'sim-1', targetId: 'record-1', fieldId: 'employeeNumber', planId: 'plan-1', snapshotId: 'snapshot-1',
    mappingId: 'map-1', mappingVersion: 2, sourceRow: 4, sourceHash: 'source-digest', approvalId: 'original-review', attemptState: 'Applied', expectedHash: 'value-digest' };
  const check = await setupApi(page, {
    'GET /audit': pageOf([{ id: 'audit-1', actorId: 'actor-1', subjectId: 'record-1', action: 'Applied', happenedAt: '2026-12-30T03:00:00Z', reason: 'Synthetic outcome' }]),
    'GET /trace/sim-1/record-1/employeeNumber': trace,
    'GET /trace/sim-1/record-1/legalName': { ...trace, fieldId: 'legalName', expectedHash: 'name-digest' },
  }, { ...tenant, roles: ['Auditor'] });
  await page.goto('/audit');
  await expect(page.getByRole('region', { name: 'Recorded events' })).toContainText('Synthetic outcome');
  await page.goto('/trace/sim-1/record-1/employeeNumber');
  await expect(page.getByRole('link', { name: 'original-review' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Field', exact: true }).selectOption('legalName');
  await expect(page.getByText('name-digest', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'original-review' })).toBeVisible();
  check();
});
