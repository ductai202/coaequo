
# Workbench development

The Slice 1 workbench is a standalone Angular application. Use Node 24.15+ (tests used Node 24.22.3) and the checked-in lockfile.

```sh
npm ci
npm run test:ci
npm run build
npm start -- --host localhost
```

The dev server proxies the API to port 5080. For browser sign-in and the full synthetic workflow, use the API-hosted build on port 5080 so the Dex callback and session share the application origin. The API image installs the locked web dependencies and serves `dist/coaequo/browser`. No provider keys are used in this slice.

Only the server grants permission, determines tenant scope and accepts mutations. The app displays returned actions, versioned evidence and typed problem states. Locale is the only client preference persisted; credentials and the session CSRF value are not stored in browser storage. See the [browser tests](../tests/browser/README.md) for validation levels.
