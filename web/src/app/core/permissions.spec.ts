import { describe, expect, it } from 'vitest';
import { allows, localReturnUrl } from './permissions';

describe('actions and sign-in navigation', () => {
  it('requires an exact explicitly returned action; never infers it from a role or asterisk', () => {
    expect(allows(['Plan.Start'], 'Plan.Start')).toBe(true);
    expect(allows(['*', 'Plan.Start.Force'], 'Plan.Start')).toBe(false);
    expect(allows(undefined, 'Plan.Start')).toBe(false);
  });
  it('accepts an in-app destination, never a different origin or an API/callback', () => {
    expect(localReturnUrl('/plans/abc/run?view=batch')).toBe('/plans/abc/run?view=batch');
    for (const url of [null, '//elsewhere.test', '/\\elsewhere.test', '/%5Celsewhere.test', 'https://elsewhere.test', '/api/v1/session/signin', '/signin-oidc', '/signin', '/%61pi/v1']) {
      expect(localReturnUrl(url)).toBe('/');
    }
  });
});
