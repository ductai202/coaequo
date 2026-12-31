
import { expect, test } from '@playwright/test';
import { pageOf, setupApi } from './support';

test('surfaces rule evidence before a mapping decision and preserves the Vietnamese draft', async ({ page }) => {
  let version = 3;
  let state = 'Unresolved';
  let note: string | undefined;
  const mapping = () => ({
    id: 'map-1', name: 'Learner fields', snapshotId: 'snapshot-1', snapshotHash: 'data-fingerprint', revision: version,
    status: 'Draft', policyVersion: 1, sourceFields: [{ name: 'employee_number', kind: 'Text', ordinal: 1 }],
    allowedActions: ['decisions'],
    fields: [{
      targetField: 'employeeNumber', dataType: 'Text', required: true, status: state,
      suggestion: { sourceField: 'employee_number', kind: 'Alias', evidence: 'Approved alias dictionary', pipeline: [{ op: 'copy', source: 'employee_number' }] },
      ...(note ? { decision: 'Accept', reason: note } : {}),
    }],
  });
  const check = await setupApi(page, {
    'GET /mappings': () => pageOf([mapping()]),
    'GET /mappings/map-1': mapping,
    'GET /mappings/map-1/versions/3/fields': mapping,
    'GET /mappings/map-1/versions/4/fields': mapping,
    'POST /mappings/map-1/decisions': (request) => {
      const decision = request.postDataJSON();
      expect(decision).toMatchObject({ expectedVersion: 3, targetField: 'employeeNumber', decision: 'Accept', reason: 'Checked the alias' });
      expect(request.headers()['x-csrf-token']).toBe('synthetic-csrf');
      version = 4; state = 'Accepted'; note = decision.reason;
      return mapping();
    }
  });
  await page.goto('/mappings/map-1');
  await page.getByRole('button', { name: /employeeNumber/ }).click();
  await expect(page.getByText('Approved alias dictionary')).toBeVisible();
  await page.getByLabel('Reason', { exact: true }).fill('Checked the alias');
  await page.getByRole('button', { name: 'VI', exact: true }).click();
  await expect(page.getByLabel('Lý do', { exact: true })).toHaveValue('Checked the alias');
  await page.getByRole('button', { name: 'Lưu quyết định' }).click();
  await expect(page.getByText('Đã xác nhận thay đổi.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Công bố ánh xạ' })).toHaveCount(0);
  check();
});

test('labels held rows as a bounded sample, never as the full plan', async ({ page }) => {
  const check = await setupApi(page, {
    'GET /mappings/map-2': {
      id: 'map-2', name: 'Status map', snapshotId: 'snap-2', snapshotHash: 'sha', revision: 7, status: 'Draft', policyVersion: 1,
      sourceFields: [], allowedActions: [], fields: [
        { targetField: 'status', dataType: 'Status', required: true, status: 'Checked',
          suggestion: { kind: 'Alias', evidence: 'Status rule', pipeline: [{ op: 'copy', source: 'st_cd' }] } }
      ]
    },
    'GET /mappings/map-2/versions/7/fields/status/preview': {
      targetField: 'status', sampleCount: 5, ready: 4, held: 1, problemCounts: [{ code: 'unknown_status', count: 1 }], coverage: 'BoundedSample',
    },
  });
  await page.goto('/mappings/map-2');
  await page.getByRole('button', { name: /status Checked/i }).click();
  const preview = page.getByRole('button', { name: 'Check bounded sample' });
  await expect(preview).toBeVisible();
  await preview.click();
  await expect(page.getByText('Bounded sample only', { exact: true })).toBeVisible();
  await expect(page.getByText('unknown_status: 1')).toBeVisible();
  check();
});
