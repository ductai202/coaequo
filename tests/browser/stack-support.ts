
import { expect, type APIResponse, type Page } from '@playwright/test';

type Role = 'engineer' | 'approver' | 'operator' | 'platform';
export async function login(page: Page, role: Role, entry: '/overview' | '/platform' = '/overview') {
  const key = 'COAEQUO_DEMO_PASSWORD_' + role.toUpperCase();
  const password = process.env[key];
  if (!password) throw new Error(`Set ${key} from the ignored local demo configuration before running the real-stack suite.`);
  await page.goto(entry);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Coaequo' })).toBeVisible();
  await page.getByRole('link', { name: 'Sign in with your organization' }).click();
  const emailInput = page.locator('input[name=login], input[type=email]').first();
  await expect(emailInput).toBeVisible({ timeout: 20_000 });
  await emailInput.fill(`coaequo-${role}@example.invalid`);
  // The password never appears in a Playwright fill action, trace or screenshot.
  await page.locator('input[type=password]').first().evaluate((input, credential) => { (input as HTMLInputElement).value = credential; }, password);
  await page.locator('form button[type=submit], form input[type=submit]').first().click();
  await expect(page.getByRole('heading', { level: 1, name: entry === '/platform' ? 'Platform console' : 'Overview' })).toBeVisible({ timeout: 30_000 });
}
export async function checked<T>(response: APIResponse): Promise<T> {
  if (response.ok()) return response.json() as Promise<T>;
  let code: string = '';
  try {
    const body = await response.json() as { code?: string };
    if (body.code && /^[a-zA-Z0-9_-]{1,80}$/.test(body.code)) code = body.code;
  } catch { /* Ignore unsafe or non-JSON errors. */ }
  throw new Error(`Synthetic stack request failed: ${response.status()} ${code}`);
}
export async function confirm(page: Page, label: string, reason: string): Promise<void> {
  await page.getByRole('button', { name: label, exact: true }).click();
  const dialog = page.getByRole('dialog', { name: label });
  await dialog.getByRole('textbox', { name: 'Reason' }).fill(reason);
  await dialog.getByRole('button', { name: 'Confirm' }).click();
}
