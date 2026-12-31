
import { expect, test } from '@playwright/test';
import { pageOf, setupApi, tenant } from './support';

test('platform metadata stays separate and park records a reason without offering resume', async ({ page }) => {
  let status = 'Running';
  const check = await setupApi(page, {
    'GET /platform/tenants': pageOf([{ id: 'tenant-a', name: 'Training Lab', status: 'Active', version: 2, allowedActions: ['status'], privatePayload: 'DO_NOT_RENDER' }]),
    'GET /platform/jobs': () => pageOf([{ id: 'job-1', tenantId: 'tenant-a', status, version: 3, allowedActions: status === 'Running' ? ['park'] : [] }]),
    'POST /platform/jobs/job-1/park': request => {
      expect(request.postDataJSON()).toEqual({ expectedVersion: 3, reason: 'Pause new dispatch for investigation' });
      status = 'Parked'; return { id: 'job-1', tenantId: 'tenant-a', status, version: 4 };
    }
  }, { ...tenant, platform: true, tenantId: null, tenantName: null, roles: ['PlatformAdmin'] });
  await page.goto('/platform');
  await expect(page.getByRole('heading', { level: 1, name: 'Platform console' })).toBeVisible();
  await expect(page.getByText('Training Lab')).toBeVisible();
  await expect(page.getByText('DO_NOT_RENDER')).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Datasets' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Jobs', exact: true }).click();
  await page.getByRole('button', { name: 'Park new dispatch' }).click();
  const dialog = page.getByRole('dialog', { name: 'Park new dispatch' });
  await dialog.getByLabel('Reason').fill('Pause new dispatch for investigation');
  await dialog.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('Parked', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /resume|retry|start/i })).toHaveCount(0);
  check();
});
