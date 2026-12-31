
import { computed, inject, Injectable, signal } from '@angular/core';
import { ActionResource, ApiClient, CsrfToken, Problem, problemFrom } from './api-client';
import { localReturnUrl } from './permissions';

export interface Session extends ActionResource {
  readonly actorId: string;
  readonly displayName: string;
  readonly tenantId: string | null;
  readonly tenantName: string | null;
  readonly roles: readonly string[];
  readonly platform: boolean;
  readonly csrfToken: string;
}
type SessionState = { kind: 'initial' | 'signed-out' } | { kind: 'ready'; session: Session } | { kind: 'error'; problem: Problem };
@Injectable({ providedIn: 'root' })
export class SessionApi {
  private readonly api = inject(ApiClient);
  private readonly csrf = inject(CsrfToken);
  private readonly value = signal<SessionState>({ kind: 'initial' });
  readonly state = this.value.asReadonly();
  readonly current = computed(() => {
    const state = this.value();
    return state.kind === 'ready' ? state.session : null;
  });
  private pending: Promise<SessionState> | null = null;
  private sessionEpoch = 0;

  refresh(): Promise<SessionState> {
    if (this.pending) return this.pending;
    const epoch = this.sessionEpoch;
    this.pending = this.read(epoch).finally(() => { this.pending = null; });
    return this.pending;
  }
  private async read(epoch: number): Promise<SessionState> {
    try {
      const session = await this.api.get<Session>('/session');
      if (epoch !== this.sessionEpoch) return this.state();
      if (!session || typeof session.actorId !== 'string' || !Array.isArray(session.roles) || typeof session.csrfToken !== 'string' || typeof session.platform !== 'boolean') {
        throw new Error('Unrecognized session response');
      }
      this.csrf.value = session.csrfToken;
      this.value.set({ kind: 'ready', session });
    } catch (error) {
      if (epoch !== this.sessionEpoch) return this.state();
      const problem = problemFrom(error);
      this.csrf.value = null;
      this.value.set(problem.status === 401 || problem.status === 403 ? { kind: 'signed-out' } : { kind: 'error', problem });
    }
    return this.state();
  }
  signinUrl(returnUrl: string | null): string {
    const safe = localReturnUrl(returnUrl);
    const platform = safe.split(/[?#]/, 1)[0] === '/platform';
    return `/api/v1/session/signin?returnUrl=${encodeURIComponent(safe)}${platform ? '&scope=platform' : ''}`;
  }
  async logout(): Promise<void> {
    await this.api.post<void>('/session/logout', {});
    this.sessionEpoch++;
    this.csrf.value = null;
    this.value.set({ kind: 'signed-out' });
  }
}
