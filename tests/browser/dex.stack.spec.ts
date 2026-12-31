
import { expect, test } from '@playwright/test';
import { login } from './stack-support';

test.describe.configure({ timeout: 75_000 });
test.use({ trace: 'off', screenshot: 'off', video: 'off' });

test('real Dex OIDC callback creates a tenant session and a visible scoped workbench', async ({ page }) => {
  await login(page, 'engineer');
  await expect(page.getByRole('link', { name: 'Datasets', exact: true }).first()).toBeVisible();
  const session = await page.request.get('/api/v1/session');
  expect(session.ok()).toBe(true);
  const { platform, roles, tenantId } = await session.json();
  expect(platform).toBe(false);
  expect(roles).toContain('Engineer');
  expect(tenantId).toBeTruthy();
  await page.goto('/platform');
  await expect(page.getByRole('heading', { level: 1, name: 'You don’t have access to this page.' })).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Coaequo' })).toBeVisible();
  expect((await page.request.get('/api/v1/session')).status()).toBe(401);
});

test('real platform session reads metadata without tenant UI access', async ({ page }) => {
  await login(page, 'platform', '/platform');
  const session = await page.request.get('/api/v1/session');
  expect(session.ok()).toBe(true);
  const { platform, roles } = await session.json();
  expect(platform).toBe(true);
  expect(roles).toContain('PlatformAdmin');
  await expect(page.getByRole('region', { name: 'Tenants' })).toBeVisible();
  await page.goto('/datasets');
  await expect(page.getByRole('heading', { level: 1, name: 'You don’t have access to this page.' })).toBeVisible();
});
