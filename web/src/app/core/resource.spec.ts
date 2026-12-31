
import { describe, expect, it } from 'vitest';
import { HttpErrorResponse } from '@angular/common/http';
import { problemFrom } from './api-client';
import { PagedResource, Resource } from './resource';

describe('workbench resource and safe errors', () => {
  it('keeps latest refresh and discards an earlier completed response', async () => {
    let resolveOld!: (value: string) => void;
    const state = new Resource<string>();
    const previous = state.refresh(() => new Promise(resolve => { resolveOld = resolve; }));
    await state.refresh(() => Promise.resolve('current scoped record'));
    resolveOld('stale record');
    await previous;
    expect(state.data()).toBe('current scoped record');
  });
  it('shows only safe error fields, not a server stack or arbitrary reason', () => {
    const problem = problemFrom(new HttpErrorResponse({
      status: 409, error: { code: 'stale_revision', correlationId: 'synthetic-request-42', detail: 'NOT_A_SAFE_MESSAGE' },
    }));
    expect(problem).toMatchObject({ key: 'stale', code: 'stale_revision', correlationId: 'synthetic-request-42' });
    expect(JSON.stringify(problem)).not.toContain('NOT_A_SAFE_MESSAGE');
  });
  it('stops extending a list when the API returns the same cursor', async () => {
    const state = new PagedResource<string>();
    await state.refresh(() => Promise.resolve({ items: ['first'], nextCursor: 'opaque' }));
    await state.append(() => Promise.resolve({ items: ['second'], nextCursor: 'opaque' }));
    expect(state.data()).toEqual({ items: ['first', 'second'], nextCursor: null });
  });
});
