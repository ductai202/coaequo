
import { expect, type Page, type Request } from '@playwright/test';

export const tenant = {
  actorId: 'actor-engineer', displayName: 'Synthetic Engineer', tenantId: 'tenant-a',
  tenantName: 'Training Lab', roles: ['Engineer'], platform: false, csrfToken: 'synthetic-csrf',
  allowedActions: ['connection-create','dataset-import','mapping-create','plan-create'],
};
export const pageOf = (items: unknown[], nextCursor: string | null = null) => ({ items, nextCursor });
type Fake = unknown | { status: number; body: unknown } | ((request: Request) => unknown | Promise<unknown>);
export async function setupApi(page: Page, routes: Record<string, Fake> = {}, session: unknown = tenant) {
  const unhandled: string[] = [];
  const pageErrors: string[] = [];
  page.on('pageerror', error => pageErrors.push(error.message));
  await page.route('**/api/v1/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace(/^\/api\/v1/, '');
    const name = request.method() + ' ' + path;
    if (name === 'GET /session') {
      await route.fulfill(session === null ? { status: 401, json: { code: 'unauthorized' } } : { json: session });
      return;
    }
    const selected = routes[name];
    if (selected === undefined) {
      unhandled.push(name);
      await route.fulfill({ status: 404, json: { code: 'unhandled_test_route' } });
      return;
    }
    const value = typeof selected === 'function' ? await selected(request) : selected;
    if (value && typeof value === 'object' && 'status' in value && 'body' in value)
      await route.fulfill({ status: value.status as number, json: value.body });
    else await route.fulfill({ json: value });
  });
  return () => { expect(unhandled).toEqual([]); expect(pageErrors).toEqual([]); };
}
