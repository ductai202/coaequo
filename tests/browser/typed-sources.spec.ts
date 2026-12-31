import { expect, test } from '@playwright/test';
import { pageOf, setupApi } from './support';

test('typed source registration is explicit, scoped to CSV and resets when adapter changes', async ({ page }) => {
  const requests: unknown[] = [];
  let rows: unknown[] = [];
  const check = await setupApi(page, {
    'GET /connections': () => pageOf(rows),
    'POST /connections': request => {
      const body = request.postDataJSON();
      requests.push(body);
      const row = { ...body, id: 'connection-' + requests.length, status: 'Ready', version: 1 };
      rows = [...rows, row];
      return row;
    },
  });
  await page.goto('/connections');
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Legacy defaults');
  await page.getByRole('button', { name: 'Register connection', exact: true }).click();
  await expect.poll(() => requests.length).toBe(1);
  expect(requests[0]).toEqual({ name: 'Legacy defaults', kind: 'CsvSource' });

  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('TMS courses');
  await page.getByRole('checkbox', { name: 'Specify source system and record type' }).check();
  await expect(page.getByRole('button', { name: 'Register connection', exact: true })).toBeDisabled();
  await page.getByRole('combobox', { name: 'Source system', exact: true }).selectOption('LegacyTms');
  await page.getByRole('combobox', { name: 'Record type', exact: true }).selectOption('course');
  await page.getByRole('button', { name: 'Register connection', exact: true }).click();
  await expect.poll(() => requests.length).toBe(2);
  expect(requests[1]).toEqual({ name: 'TMS courses', kind: 'CsvSource', sourceSystem: 'LegacyTms', entityKind: 'course' });
  await expect(page.getByRole('row').filter({ hasText: 'TMS courses' })).toContainText('Legacy TMS');
  await expect(page.getByRole('row').filter({ hasText: 'TMS courses' })).toContainText('Courses');

  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Simulator');
  await page.getByRole('combobox', { name: 'Adapter', exact: true }).selectOption('LearnerSimulator');
  await expect(page.getByRole('combobox', { name: 'Source system', exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: 'Register connection', exact: true }).click();
  await expect.poll(() => requests.length).toBe(3);
  expect(requests[2]).toEqual({ name: 'Simulator', kind: 'LearnerSimulator', targetNamespace: 'primary' });
  await page.getByRole('combobox', { name: 'Adapter', exact: true }).selectOption('CsvSource');
  await expect(page.getByRole('checkbox', { name: 'Specify source system and record type' })).not.toBeChecked();
  await expect(page.getByRole('combobox', { name: 'Source system', exact: true })).toHaveCount(0);
  check();
});

test('typed target export is labeled evidence-only, and metadata stays visible in EN and VI', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 900 });
  const snapshot = { id: 'snap-typed', datasetId: 'dataset-typed', status: 'Sealed', revision: 1, read: 3, accepted: 3, rejected: 0, allowedActions: [],
    createdAt: '2026-12-30T01:00:00Z', sourceSystem: 'TargetExport', entityKind: 'enrollment', sourceConnectionId: 'csv-target' };
  const check = await setupApi(page, {
    'GET /connections': pageOf([{ id: 'csv-target', name: 'Target comparison', kind: 'CsvSource', status: 'Ready', version: 1, sourceSystem: 'TargetExport', entityKind: 'enrollment' }]),
    'GET /datasets': pageOf([{ id: 'dataset-typed', name: 'Target enrollment export', sourceConnectionId: 'csv-target', latestSnapshot: snapshot }]),
    'GET /datasets/dataset-typed/snapshots': pageOf([snapshot]),
    'GET /snapshots/snap-typed/profile': { snapshot, complete: true, fields: [], rejections: [] },
  });
  await page.goto('/datasets');
  await expect(page.getByRole('row').filter({ hasText: 'Target enrollment export' })).toContainText('Evidence only');
  await page.getByRole('link', { name: 'Target enrollment export' }).click();
  await expect(page.getByRole('region', { name: 'Snapshots' })).toContainText('Enrollments');
  await page.getByRole('link', { name: 'Data profile' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Data profile' })).toBeVisible();
  await expect(page.getByText('Evidence only', { exact: true })).toBeVisible();
  await expect(page.getByText('Enrollments', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Create mapping' })).toHaveCount(0);
  await expect(page.getByText('Mapping for this typed source is not available yet.', { exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByText('Chỉ dùng đối chiếu', { exact: true })).toBeVisible();
  await expect(page.getByText('Đăng ký học', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Tạo ánh xạ' })).toHaveCount(0);
  check();
});

test('legacy snapshots retain their mapping action; incomplete typed metadata fails safe', async ({ page }) => {
  const base = { datasetId: 'd', status: 'Sealed', revision: 1, read: 1, accepted: 1, rejected: 0, allowedActions: [] };
  const check = await setupApi(page, {
    'GET /snapshots/legacy/profile': { snapshot: { ...base, id: 'legacy' }, complete: true, fields: [], rejections: [] },
    'GET /snapshots/partial/profile': { snapshot: { ...base, id: 'partial', sourceSystem: 'LegacyTms' }, complete: true, fields: [], rejections: [] },
  });
  await page.goto('/snapshots/legacy/profile');
  await expect(page.getByRole('link', { name: 'Create mapping' })).toBeVisible();
  await page.goto('/snapshots/partial/profile');
  await expect(page.getByRole('link', { name: 'Create mapping' })).toHaveCount(0);
  check();
});

test('direct legacy mapping request for a typed snapshot explains the server refusal', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /mappings': pageOf([]),
    'POST /mappings': { status: 409, body: { code: 'typed_snapshot_requires_v2' } },
  });
  await page.goto('/mappings?snapshotId=typed-snapshot');
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Synthetic typed mapping');
  await page.getByRole('button', { name: 'Create mapping', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Mapping for this typed source is not available yet.');
  check();
});

test('users without source creation permission cannot see or submit typed source controls', async ({ page }) => {
  const check = await setupApi(page, { 'GET /connections': pageOf([]) },
    { actorId: 'reader', tenantId: 'tenant-a', displayName: 'Reader', roles: ['Auditor'], csrfToken: 'fake',
      platform: false, allowedActions: [] });
  await page.goto('/connections');
  await expect(page.getByRole('checkbox', { name: 'Specify source system and record type' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Register connection', exact: true })).toHaveCount(0);
  check();
});
