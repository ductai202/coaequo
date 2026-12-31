
import { HttpClient, HttpErrorResponse, HttpInterceptorFn, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, throwError } from 'rxjs';
import { MessageKey } from './locale-service';

export interface Page<T> { readonly items: readonly T[]; readonly nextCursor?: string | null; }
export interface ActionResource { readonly allowedActions?: readonly string[] | null; }
export interface Problem {
  readonly status: number;
  readonly key: MessageKey;
  readonly code?: string;
  readonly correlationId?: string;
  readonly existingSnapshotId?: string;
  readonly existingDatasetId?: string;
}
function textRef(input: unknown): string | undefined {
  return typeof input === 'string' && /^[\w.:/-]{1,128}$/.test(input) ? input : undefined;
}
export function problemFrom(error: unknown): Problem {
  if (error instanceof HttpErrorResponse) {
    const key: MessageKey = ({
      400: 'invalid', 401: 'sessionRequired', 403: 'forbidden', 404: 'missing',
      409: 'stale', 412: 'stale', 422: 'invalid', 429: 'rateLimited',
    } as Record<number, MessageKey>)[error.status] ?? 'serverUnavailable';
    const body = error.error as Record<string, unknown> | null;
    return {
      status: error.status, key, code: textRef(body?.['code']),
      correlationId: textRef(body?.['correlationId'] ?? error.headers.get('x-request-id')),
      existingSnapshotId: textRef(body?.['existingSnapshotId']),
      existingDatasetId: textRef(body?.['existingDatasetId'])
    };
  }
  return { status: 0, key: 'serverUnavailable' };
}

@Injectable({ providedIn: 'root' })
export class CsrfToken {
  // Memory only, never kept in storage or placed in a URL.
  value: string | null = null;
}
export const csrfInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith('/api/v1/') || ['GET', 'HEAD', 'OPTIONS'].includes(req.method)) return next(req);
  const token = inject(CsrfToken).value;
  if (!token) return throwError(() => new HttpErrorResponse({ status: 401, statusText: 'Public session required' }));
  return next(req.clone({ setHeaders: { 'x-csrf-token': token } }));
};

@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);
  get<T>(path: string, params: Record<string, string> = {}): Promise<T> {
    return firstValueFrom(this.http.get<T>(`/api/v1${path}`, { params: new HttpParams({ fromObject: params }), timeout: 20_000 }));
  }
  // Sources and Mapping return bounded ID-ordered arrays, unlike the other page endpoints.
  async sourcePage<T extends { id: string }>(path: string, after?: string): Promise<Page<T>> {
    const limit = 50;
    const params: Record<string, string> = { limit: String(limit) };
    if (after) params['after'] = after;
    const page = await this.get<T[] | Page<T>>(path, params);
    if (Array.isArray(page)) {
      return { items: page, nextCursor: page.length === limit ? page[limit - 1]?.id ?? null : null };
    }
    if (!page || !Array.isArray(page.items)) throw new Error('Unrecognized sources page');
    return page;
  }
  post<T>(path: string, body: unknown, idempotencyKey?: string): Promise<T> {
    return firstValueFrom(this.http.post<T>(`/api/v1${path}`, body, {
      timeout: body instanceof FormData ? 180_000 : 35_000,
      headers: idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : {},
    }));
  }
}
export const part = encodeURIComponent;
