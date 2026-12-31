
import { signal } from '@angular/core';
import { Page, Problem, problemFrom } from './api-client';

// Bounded paged reads: later refreshes cannot be overwritten by older in-flight responses.
export class Resource<T> {
  readonly data = signal<T | null>(null);
  readonly loading = signal(false);
  readonly error = signal<Problem | null>(null);
  private generation = 0;
  async refresh(load: () => Promise<T>, reset = true): Promise<void> {
    const request = ++this.generation;
    this.loading.set(true);
    this.error.set(null);
    if (reset) this.data.set(null);
    try {
      const data = await load();
      if (request === this.generation) this.data.set(data);
    } catch (error) {
      if (request === this.generation) this.error.set(problemFrom(error));
    } finally {
      if (request === this.generation) this.loading.set(false);
    }
  }
}
export class PagedResource<T> extends Resource<Page<T>> {
  async append(load: (cursor: string) => Promise<Page<T>>): Promise<void> {
    const existing = this.data();
    if (this.loading() || !existing?.nextCursor) return;
    const cursor = existing.nextCursor;
    await this.refresh(async () => {
      const page = await load(cursor);
      return { items: [...existing.items, ...page.items], nextCursor: page.nextCursor === cursor ? null : page.nextCursor };
    }, false);
  }
}
export class Command {
  readonly busy = signal(false);
  readonly error = signal<Problem | null>(null);
  readonly saved = signal(false);
  async run<T>(execute: () => Promise<T>, onSuccess: (value: T) => Promise<void> | void): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    this.saved.set(false);
    try {
      const value = await execute();
      this.saved.set(true);
      await onSuccess(value);
    } catch (error) {
      this.error.set(problemFrom(error));
    } finally {
      this.busy.set(false);
    }
  }
}
