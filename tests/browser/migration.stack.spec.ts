
import { expect, test, type Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { checked, confirm, login } from './stack-support';

type Identified = { id: string };
const ui = (path: string) => process.env['COAEQUO_STACK_LATEST_UI'] === '1' ? 'http://localhost:4200' + path : path;
const beforePost = (page: Page, suffix: string) => page.waitForResponse(response =>
  response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith(suffix));

test.use({ actionTimeout: 25_000, navigationTimeout: 25_000, trace: 'off', screenshot: 'off', video: 'off' });
test('real learner CSV, independent approval, durable dispatch and deterministic reconciliation', async ({ browser, page, baseURL }) => {
  test.setTimeout(240_000);
  await login(page, 'engineer');
  const csrf = await checked<{ csrfToken: string }>(await page.request.get('/api/v1/session'));

  // Prepare dedicated synthetic connections using the same authenticated API (no route stubs).
  const runTag = randomUUID().replaceAll('-', '').slice(0, 12);
  const headers = { 'x-csrf-token': csrf.csrfToken };
  const source = await checked<Identified>(await page.request.post('/api/v1/connections', { headers, data: { name: 'CSV ' + runTag, kind: 'CsvSource' } }));
  const destination = await checked<Identified>(await page.request.post('/api/v1/connections', { headers, data: { name: 'Target ' + runTag, kind: 'LearnerSimulator', targetNamespace: 'primary' } }));
  await page.goto(ui('/datasets'));
  await page.getByRole('combobox', { name: 'Source', exact: true }).selectOption(source.id);
  await page.getByRole('textbox', { name: 'Dataset name' }).fill('Synthetic browser learner ' + runTag);
  const syntheticEmployee = '00' + Number.parseInt(runTag, 16).toString();
  await page.getByLabel('CSV file').setInputFiles({
    name: 'synthetic-learner.csv', mimeType: 'text/csv',
    buffer: Buffer.from(`tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version\nTMS-${runTag},${syntheticEmployee},Synthetic Browser Learner,fixture@example.invalid,1,2024-04-28,3\n`),
  });
  await page.getByRole('checkbox', { name: 'The first row contains column names' }).check();
  const imported = beforePost(page, '/datasets/imports');
  await page.getByRole('button', { name: 'Import CSV' }).click();
  const importResult = await imported;
  expect(importResult.ok()).toBeTruthy();
  const snapshot: Identified = await importResult.json();
  const profileUrl = `/snapshots/${snapshot.id}/profile`;
  await expect.poll(async () => {
    const response = await page.request.get('/api/v1' + profileUrl);
    if (!response.ok()) return 'pending';
    return (await response.json()).snapshot.status;
  }, { timeout: 60_000 }).toBe('Sealed');
  await page.goto(ui(profileUrl));
  await expect(page.getByRole('region', { name: 'Schema', exact: true })).toContainText('emp_no');
  await page.getByRole('link', { name: 'Create mapping', exact: true }).click();
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Learner mapping ' + runTag);
  await page.getByRole('button', { name: 'Create mapping', exact: true }).click();
  await expect(page).toHaveURL(/\/mappings\/[^/?]+$/);
  for (const field of ['employeeNumber','legalName','status','hireDate','sourceVersion']) {
    await page.getByRole('button', { name: new RegExp('^' + field + '\\b') }).click();
    await page.getByRole('combobox', { name: 'Decision' }).selectOption('Accept');
    await page.getByRole('textbox', { name: 'Reason', exact: true }).fill('Verified synthetic source rule');
    const saved = beforePost(page, '/decisions');
    await page.getByRole('button', { name: 'Save decision' }).click();
    expect((await saved).ok()).toBe(true);
  }
  const published = beforePost(page, '/publish');
  await confirm(page, 'Publish mapping', 'Checked the typed rules for this synthetic learner.');
  expect((await published).ok()).toBe(true);
  await page.getByRole('link', { name: 'Create plan draft' }).click();
  await page.getByRole('combobox', { name: 'Destination', exact: true }).selectOption(destination.id);
  const created = beforePost(page, '/plans');
  await page.getByRole('button', { name: 'Create plan draft', exact: true }).click();
  const createdResponse = await created;
  expect(createdResponse.ok()).toBe(true);
  const plan: Identified = await createdResponse.json();
  const validated = beforePost(page, '/validate');
  await page.getByRole('button', { name: 'Validate scope' }).click();
  const validatedResponse = await validated;
  expect(validatedResponse.ok()).toBe(true);
  expect(await validatedResponse.json()).toMatchObject({ eligible: 1, held: 0 });
  const approvalRequested = beforePost(page, '/approval-requests');
  await confirm(page, 'Request approval', 'Review the exact one-learner scope.');
  const approvalResponse = await approvalRequested;
  expect(approvalResponse.ok()).toBe(true);
  const approval: Identified & { contentHash: string } = await approvalResponse.json();

  const approverContext = await browser.newContext({ baseURL });
  const operatorContext = await browser.newContext({ baseURL });
  try {
    const approver = await approverContext.newPage();
    await login(approver, 'approver');
    await approver.goto(ui('/approvals/' + approval.id));
    await expect(approver.getByText(approval.contentHash, { exact: true })).toBeVisible();
    const decision = beforePost(approver, '/decision');
    await confirm(approver, 'Approve exact scope', 'Independently approved this exact synthetic scope.');
    expect((await decision).ok()).toBe(true);

    const operator = await operatorContext.newPage();
    await login(operator, 'operator');
    await operator.goto(ui(`/plans/${plan.id}/run`));
    const started = beforePost(operator, '/start');
    await confirm(operator, 'Start approved run', 'Dispatch the one approved synthetic learner.');
    expect((await started).ok()).toBe(true);
    await expect.poll(async () => {
      const response = await operator.request.get(`/api/v1/plans/${plan.id}/run`);
      if (!response.ok()) return null;
      const result = await response.json();
      return { applied: result.counts.applied, unknown: result.counts.unknown, state: result.plan.state };
    }, { timeout: 60_000 }).toEqual({ applied: 1, unknown: 0, state: 'NeedsReconciliation' });
    await operator.getByRole('link', { name: 'Reconciliation', exact: true }).click();
    const reconciled = beforePost(operator, '/reconciliation');
    await confirm(operator, 'Compare with destination', 'Verify the actual target identity and values.');
    const reconciledResponse = await reconciled;
    expect(reconciledResponse.ok()).toBe(true);
    expect(await reconciledResponse.json()).toMatchObject({ matched: 1, unknown: 0, changed: 0, missing: 0, duplicates: 0 });
    await expect(operator.getByText('Matched', { exact: true })).toBeVisible();
  } finally {
    await approverContext.close();
    await operatorContext.close();
  }
});
