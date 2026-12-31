
# Browser verification

From this directory with Node 24.15+:

```sh
npm ci
npx playwright install chromium
npm run test:ui
```

The `chromium` project launches the real Angular app with deterministic API responses intercepted by Playwright. It tests client behavior, not authorization or persistence on the API. It includes EN/VI, 320–1440 px reflow and keyboard focus, request shape and safety-critical empty, stale and uncertain states.

To verify the actual stack, build and start the synthetic Compose setup using the [local workflow](../../deploy/scripts/check-local.ps1). Run against the API-hosted UI, not Angular's development server. Set `COAEQUO_STACK_URL=http://localhost:5080` and load `COAEQUO_DEMO_PASSWORD_ENGINEER`, `COAEQUO_DEMO_PASSWORD_APPROVER`, `COAEQUO_DEMO_PASSWORD_OPERATOR` and `COAEQUO_DEMO_PASSWORD_PLATFORM` from the ignored local demo environment into the test process. Never print or commit those variables. Then run:

```sh
npm run test:stack
```

The stack project uses real Dex sessions, distinct actors, a uniquely named synthetic learner, the durable worker and the synthetic destination. It does not intercept APIs. Credentialed browser traces, screenshots and video are disabled. Test results produced by one project do not establish that the other project passed.
