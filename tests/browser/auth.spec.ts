
import { expect, test } from '@playwright/test';
import { setupApi, tenant } from './support';

test('signed out users are redirected to organization sign-in without a role picker', async ({ page }) => {
  const check = await setupApi(page, {}, null);
  await page.goto('/datasets');
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Coaequo' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Sign in with your organization' })).toHaveAttribute('href', '/api/v1/session/signin?returnUrl=%2Fdatasets');
  await expect(page.getByRole('combobox')).toHaveCount(0);
  check();
});

test('locale toggles tenant navigation and keeps it through reload', async ({ page }) => {
  const check = await setupApi(page, { 'GET /workspace/overview': { datasetCount: 0, planCount: 0 } });
  await page.goto('/overview');
  await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible();
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Tổng quan' })).toBeVisible();
  await expect(page.locator('html')).toHaveAttribute('lang', 'vi');
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Tổng quan' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Bảng điều khiển nền tảng' })).toHaveCount(0);
  check();
});

test('tenant cannot open platform console; platform does not enter tenant workbench', async ({ page }) => {
  const check = await setupApi(page);
  await page.goto('/platform');
  await expect(page.getByRole('heading', { level: 1, name: 'You don’t have access to this page.' })).toBeVisible();
  check();
  await page.unrouteAll();
  const checkPlatform = await setupApi(page, {}, { ...tenant, roles: ['PlatformAdmin'], platform: true, tenantId: null, tenantName: null });
  await page.goto('/datasets');
  await expect(page.getByRole('heading', { level: 1, name: 'You don’t have access to this page.' })).toBeVisible();
  checkPlatform();
});
