
import { expect, test } from '@playwright/test';
import { setupApi } from './support';

test('imports a CSV with the current CSRF token and shows server accounting before mapping', async ({ page }) => {
  const snapshot = { id: 'snapshot-1', datasetId: 'dataset-1', status: 'Sealed', revision: 1, sha256: 'synthetic-content-digest', read: 3, accepted: 2, rejected: 1, allowedActions: [], createdAt: '2026-12-30T01:00:00Z' };
  let uploaded = false;
  const check = await setupApi(page, {
    'GET /connections': [{ id: 'csv', name: 'CSV source', kind: 'CsvSource', status: 'Ready', version: 1 }],
    'GET /datasets': () => uploaded ? [{ id: 'dataset-1', name: 'Synthetic learners', sourceConnectionId: 'csv', latestSnapshot: snapshot }] : [],
    'GET /datasets/dataset-1/snapshots': [snapshot],
    'GET /snapshots/snapshot-1/profile': { snapshot, complete: true, fields: [{ name: 'employee_number', ordinal: 0, dataType: 'Text', presence: { missing: 0, null: 0, empty: 0, placeholder: 0, value: 2 }, distinctCount: 2, candidateKey: true, classifiedPersonal: false }], rejections: [{ code: 'invalid_row', count: 1 }] },
    'POST /datasets/imports': (request) => {
      expect(request.headers()['x-csrf-token']).toBe('synthetic-csrf');
      expect(request.postData()).toContain('filename="learners.csv"');
      expect(request.postData()).toContain('Synthetic learners');
      uploaded = true;
      return snapshot;
    },
  });
  await page.goto('/datasets');
  await expect(page.getByText('No datasets yet. Import a synthetic CSV to begin.')).toBeVisible();
  await expect(page.getByRole('combobox', { name: 'Source', exact: true }).locator('option[value=csv]')).toHaveCount(1);
  await page.getByRole('combobox', { name: 'Source', exact: true }).selectOption('csv');
  await page.getByLabel('Dataset name').fill('Synthetic learners');
  await page.getByLabel('CSV file').setInputFiles({ name: 'learners.csv', mimeType: 'text/csv', buffer: Buffer.from('employee_number\n42\n43\n') });
  await expect(page.getByRole('button', { name: 'Import CSV' })).toBeDisabled();
  await page.getByRole('checkbox', { name: 'The first row contains column names' }).check();
  await page.getByRole('button', { name: 'Import CSV' }).click();
  await page.getByRole('link', { name: 'Data profile' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Data profile' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Schema' })).toContainText('employee_number');
  await expect(page.getByRole('link', { name: 'Create mapping' })).toBeVisible();
  check();
});

test('working snapshot is visibly separate and cannot be mapped', async ({ page }) => {
  const snapshot = { id: 'working', datasetId: 'dataset-1', status: 'Importing', revision: 1, read: 3, accepted: 2, rejected: 1, allowedActions: [] };
  const check = await setupApi(page, { 'GET /snapshots/working/profile': { snapshot, complete: false, fields: [], rejections: [] } });
  await page.goto('/snapshots/working/profile');
  await expect(page.getByText('This import is not sealed yet.', { exact: false })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Create mapping' })).toHaveCount(0);
  check();
});
