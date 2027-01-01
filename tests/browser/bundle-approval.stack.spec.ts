import { expect, test } from '@playwright/test';

// Real live-API browser E2E for S02-T05 (zero route mocks, zero stubbed responses).
// Requires COAEQUO_STACK_URL, COAEQUO_T05_PLAN_ID, and COAEQUO_T05_EXPIRED_APPROVAL_ID.
test.use({ actionTimeout: 25_000, navigationTimeout: 25_000, trace: 'off', screenshot: 'off', video: 'off' });

test('full T05 live-browser independent approval, ADR0051 renewal, and policy-change successor without dispatch', async ({ browser, baseURL }) => {
  const planId = process.env['COAEQUO_T05_PLAN_ID'];
  const expiredApprovalId = process.env['COAEQUO_T05_EXPIRED_APPROVAL_ID'];
  const successorPredPlanId = process.env['COAEQUO_T05_SUCCESSOR_PRED_ID'];
  const successorNewMapId = process.env['COAEQUO_T05_SUCCESSOR_MAP_ID'];
  const successorSnapshotId = process.env['COAEQUO_T05_SUCCESSOR_SNAP_ID'];
  test.skip(!planId || !expiredApprovalId, 'Set COAEQUO_T05_PLAN_ID and COAEQUO_T05_EXPIRED_APPROVAL_ID from the live T05 harness.');

  const requesterContext = await browser.newContext({
    baseURL,
    extraHTTPHeaders: { 'X-Approval-Fixture': 'requester' },
  });
  const approverContext = await browser.newContext({
    baseURL,
    extraHTTPHeaders: { 'X-Approval-Fixture': 'reviewer' },
  });

  try {
    // 1. Requester (Engineer) opens validated bundle plan and requests independent approval.
    const requester = await requesterContext.newPage();
    await requester.goto(`/bundle-plans/${planId}`);
    await expect(requester.getByRole('button', { name: 'Request bundle approval', exact: true })).toBeVisible();
    await requester.getByRole('button', { name: 'Request bundle approval', exact: true }).click();
    const requestDialog = requester.getByRole('dialog', { name: 'Request bundle approval' });
    await requestDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E independent review request');
    const requested = requester.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/approval-requests'));
    await requestDialog.getByRole('button', { name: 'Confirm' }).click();
    const requestRes = await requested;
    expect(requestRes.status()).toBe(200);
    const createdApproval = await requestRes.json() as { id: string; contentHash: string; scopeHash: string };
    await expect(requester).toHaveURL(new RegExp(`/bundle-approvals/${createdApproval.id}$`));
    await expect(requester.getByText(createdApproval.scopeHash, { exact: true })).toBeVisible();
    // Requester cannot self-approve even though fixture has Engineer+Approver roles.
    await expect(requester.getByRole('button', { name: 'Approve exact scope', exact: true })).toHaveCount(0);
    await expect(requester.getByRole('button', { name: 'Reject request', exact: true })).toHaveCount(0);

    // 2. Independent Approver reviews exact scope & exclusions and approves.
    const approver = await approverContext.newPage();
    await approver.goto(`/bundle-approvals/${createdApproval.id}`);
    await expect(approver.getByText(createdApproval.contentHash, { exact: true })).toBeVisible();
    await expect(approver.getByText(createdApproval.scopeHash, { exact: true })).toBeVisible();
    await expect(approver.getByRole('heading', { name: 'Included validation candidates' })).toBeVisible();
    await expect(approver.getByRole('heading', { name: 'Excluded or blocked items' })).toBeVisible();
    await approver.getByRole('button', { name: 'Approve exact scope', exact: true }).click();
    const approveDialog = approver.getByRole('dialog', { name: 'Approve exact scope' });
    await approveDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E independent approval');
    const decided = approver.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/decision'));
    await approveDialog.getByRole('button', { name: 'Confirm' }).click();
    const decideRes = await decided;
    expect(decideRes.status()).toBe(200);
    await expect(approver.getByRole('heading', { name: 'Approval receipt' })).toBeVisible();
    await expect(approver.getByText('Approved', { exact: true }).first()).toBeVisible();
    // Zero dispatch/start controls even after approval.
    await expect(approver.getByRole('button', { name: /start|resume/i })).toHaveCount(0);

    // 3. ADR0051 Option B: Engineer renews an expired pre-dispatch unchanged scope in the real UI.
    await requester.goto(`/bundle-approvals/${expiredApprovalId}`);
    await expect(requester.getByRole('button', { name: 'Renew expired scope', exact: true })).toBeVisible();
    await requester.getByRole('button', { name: 'Renew expired scope', exact: true }).click();
    const renewDialog = requester.getByRole('dialog', { name: 'Renew expired scope' });
    await renewDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E ADR0051 pre-dispatch renewal');
    const renewed = requester.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/renewals'));
    await renewDialog.getByRole('button', { name: 'Confirm' }).click();
    const renewRes = await renewed;
    expect(renewRes.status()).toBe(200);
    const renewedApproval = await renewRes.json() as { id: string; supersedesApprovalId: string };
    expect(renewedApproval.supersedesApprovalId).toBe(expiredApprovalId);
    await expect(requester).toHaveURL(new RegExp(`/bundle-approvals/${renewedApproval.id}$`));
    await expect(requester.getByText(expiredApprovalId, { exact: true })).toBeVisible();

    // 4. Independent Approver approves the renewed scope.
    await approver.goto(`/bundle-approvals/${renewedApproval.id}`);
    await expect(approver.getByText(expiredApprovalId, { exact: true })).toBeVisible();
    await approver.getByRole('button', { name: 'Approve exact scope', exact: true }).click();
    const renewApproveDialog = approver.getByRole('dialog', { name: 'Approve exact scope' });
    await renewApproveDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E independent approval of renewed scope');
    const renewDecided = approver.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/decision'));
    await renewApproveDialog.getByRole('button', { name: 'Confirm' }).click();
    expect((await renewDecided).status()).toBe(200);
    await expect(approver.getByRole('heading', { name: 'Approval receipt' })).toBeVisible();

    // 5. T05-B: Policy-change successor created, validated, requested, and independently approved in real UI.
    if (successorPredPlanId && successorNewMapId && successorSnapshotId) {
      await requester.goto(`/bundle-plans/${successorPredPlanId}`);
      await expect(requester.getByRole('heading', { name: 'Policy-change successor' })).toBeVisible();
      await requester.getByRole('checkbox').first().check();
      await requester.locator(`#successor-map-${successorSnapshotId}`).selectOption(successorNewMapId);
      await requester.getByRole('button', { name: 'Create policy-change successor', exact: true }).click();
      const succDialog = requester.getByRole('dialog', { name: 'Create policy-change successor' });
      await succDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E policy-change successor');
      const succCreated = requester.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/successors'));
      await succDialog.getByRole('button', { name: 'Confirm' }).click();
      const succRes = await succCreated;
      expect(succRes.status()).toBe(201);
      const succPlan = await succRes.json() as { id: string; parentPlanId: string };
      expect(succPlan.parentPlanId).toBe(successorPredPlanId);
      await expect(requester).toHaveURL(new RegExp(`/bundle-plans/${succPlan.id}$`));
      await expect(requester.getByRole('link', { name: successorPredPlanId, exact: true })).toBeVisible();

      // Validate successor in UI (only transferred row materialized!)
      const succValidated = requester.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/validate'));
      await requester.getByRole('button', { name: 'Validate bundle', exact: true }).click();
      const succValRes = await succValidated;
      expect(succValRes.status()).toBe(200);
      expect(await succValRes.json()).toMatchObject({ total: 1, eligible: 1, held: 0, rejected: 0 });

      // Request independent approval on successor in UI
      await requester.getByRole('button', { name: 'Request bundle approval', exact: true }).click();
      const succReqDialog = requester.getByRole('dialog', { name: 'Request bundle approval' });
      await succReqDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E successor approval request');
      const succAppReq = requester.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/approval-requests'));
      await succReqDialog.getByRole('button', { name: 'Confirm' }).click();
      const succAppRes = await succAppReq;
      expect(succAppRes.status()).toBe(200);
      const succApp = await succAppRes.json() as { id: string };

      // Independent Approver approves successor in UI
      await approver.goto(`/bundle-approvals/${succApp.id}`);
      await approver.getByRole('button', { name: 'Approve exact scope', exact: true }).click();
      const succDecDialog = approver.getByRole('dialog', { name: 'Approve exact scope' });
      await succDecDialog.getByRole('textbox', { name: 'Reason' }).fill('Live E2E successor independent approval');
      const succDecided = approver.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/decision'));
      await succDecDialog.getByRole('button', { name: 'Confirm' }).click();
      expect((await succDecided).status()).toBe(200);
      await expect(approver.getByRole('heading', { name: 'Approval receipt' })).toBeVisible();
    }
  } finally {
    await requesterContext.close();
    await approverContext.close();
  }
});
