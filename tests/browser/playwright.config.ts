
import { defineConfig, devices } from '@playwright/test';
import { resolve } from 'node:path';

const stack = process.env['COAEQUO_STACK_URL'];
if (stack) {
  const host = new URL(stack);
  if (!['localhost', '127.0.0.1', '[::1]'].includes(host.hostname) || !['http:', 'https:'].includes(host.protocol))
    throw new Error('Coaequo browser tests only use a local synthetic stack.');
}
const t05Only = process.env['COAEQUO_T05_LIVE_ONLY'] === '1';
if (t05Only && !stack) throw new Error('T05 live test requires the local synthetic stack URL.');
const t05Browser = t05Only && !process.env['CI'] && process.env['COAEQUO_T05_BROWSER_CHANNEL'] === 'msedge' ? { channel: 'msedge' } : {};
const uiUrl = 'http://localhost:4200';
const liveUiProxy = !!stack && process.env['COAEQUO_STACK_LATEST_UI'] === '1';
export default defineConfig({
  testDir: '.',
  fullyParallel: true,
  forbidOnly: !!process.env['CI'],
  workers: 2,
  retries: 0,
  reporter: 'list',
  use: { trace: 'retain-on-failure', screenshot: 'only-on-failure' },
  projects: stack
    ? [{ name: 'chromium-stack', testMatch: t05Only ? '**/bundle-approval.stack.spec.ts' : '**/*.stack.spec.ts', testIgnore: t05Only ? [] : '**/bundle-approval.stack.spec.ts', use: { ...devices['Desktop Chrome'], ...t05Browser, baseURL: stack } }]
    : [{ name: 'chromium', testIgnore: '**/*.stack.spec.ts', use: { ...devices['Desktop Chrome'], baseURL: uiUrl } }],
  webServer: stack && !liveUiProxy ? undefined : {
    cwd: resolve('../..', 'web'),
    command: 'node node_modules/@angular/cli/bin/ng.js serve --host localhost --port 4200' + (liveUiProxy ? ' --configuration production' : ''),
    url: uiUrl,
    reuseExistingServer: !process.env['CI'],
    timeout: 120_000,
  },
});
