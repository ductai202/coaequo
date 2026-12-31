import { expect, test } from '@playwright/test';
import { pageOf, setupApi } from './support';

test('invalid CSV has an associated bilingual error that clears after correction', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 900 });
  const check = await setupApi(page, {
    'GET /connections': pageOf([{ id: 'csv', name: 'Synthetic source', kind: 'CsvSource', status: 'Ready', version: 1 }]),
    'GET /datasets': pageOf([]),
  });
  await page.goto('/datasets');
  await page.locator('select[name=sourceConnectionId]').selectOption('csv');
  await page.locator('input[name=datasetName]').fill('Synthetic import');
  await page.locator('input[name=hasHeader]').check();
  const submit = page.locator('form button[type=submit]');
  const file = page.locator('input[type=file][name=file]');
  await expect(file).toHaveAccessibleName('CSV file');
  await expect(file).not.toHaveAttribute('aria-invalid', 'true');
  await file.setInputFiles({ name: 'empty.csv', mimeType: 'text/csv', buffer: Buffer.alloc(0) });
  await expect(file).toHaveAttribute('aria-invalid', 'true');
  await expect(file).toHaveAccessibleDescription('Choose a nonempty CSV file.');
  await expect(page.getByRole('alert')).toHaveText('Choose a nonempty CSV file.');
  await expect(submit).toBeDisabled();

  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(file).toHaveAccessibleName('T\u1ec7p CSV');
  await expect(file).toHaveAccessibleDescription('Ch\u1ecdn t\u1ec7p CSV kh\u00f4ng r\u1ed7ng.');
  await expect(page.getByRole('alert')).toHaveText('Ch\u1ecdn t\u1ec7p CSV kh\u00f4ng r\u1ed7ng.');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await file.setInputFiles({ name: 'ok.csv', mimeType: 'text/csv', buffer: Buffer.from('id\n001\n') });
  await expect(file).not.toHaveAttribute('aria-invalid', 'true');
  await expect(file).not.toHaveAttribute('aria-describedby', 'csv-file-error');
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expect(submit).toBeEnabled();
  check();
});
