
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { PlanView, RunItem, RunView } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

type Operation = 'start' | 'pause' | 'resume' | 'cancel';
@Component({
  selector: 'cq-run',
  imports: [RouterLink, BadgeComponent, FeedbackComponent, TableComponent, ActionDialogComponent],
  templateUrl: './run.html',
})
export class RunComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  protected readonly selection = signal<ReadonlySet<string>>(new Set());
  private readonly id = signal('');
  protected readonly run = new Resource<RunView>();
  protected readonly items = new PagedResource<RunItem>();
  protected readonly command = new Command();
  protected readonly operations: readonly { key: Operation; label: MessageKey; help: MessageKey; intent: 'primary' | 'danger' | '' }[] = [
    { key: 'start', label: 'startRun', help: 'approverIndependent', intent: 'primary' },
    { key: 'pause', label: 'pauseRun', help: 'safeReview', intent: '' },
    { key: 'resume', label: 'resumeRun', help: 'safeReview', intent: '' },
    { key: 'cancel', label: 'cancelRun', help: 'cancellingHelp', intent: 'danger' },
  ];
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('planId') ?? '');
      this.refresh();
    });
  }
  protected refresh(): void {
    this.selection.set(new Set());
    const path = `/plans/${part(this.id())}/run`;
    const read = this.api.get<RunView>(path);
    void this.run.refresh(() => read);
    void this.items.refresh(async () => {
      const result = await read;
      return { items: result.items ?? [], nextCursor: result.nextCursor == null ? null : String(result.nextCursor) };
    });
  }
  protected more(): void {
    void this.items.append(async cursor => {
      const result = await this.api.get<RunView>(`/plans/${part(this.id())}/run`, { cursor });
      return { items: result.items ?? [], nextCursor: result.nextCursor == null ? null : String(result.nextCursor) };
    });
  }
  protected canSelect(run: RunView, item: RunItem): boolean {
    return (item.state === 'Held' || item.state === 'Rejected')
      && allows(run.plan.allowedActions, 'child-plans')
      && allows(item.allowedActions, 'child-plans');
  }
  protected select(run: RunView, item: RunItem, event: Event): void {
    if (!this.canSelect(run, item)) return;
    const next = new Set(this.selection());
    if ((event.target as HTMLInputElement).checked) next.add(item.id); else next.delete(item.id);
    this.selection.set(next);
  }
  protected child(run: RunView, reason: string): void {
    if (!allows(run.plan.allowedActions, 'child-plans') || !this.selection().size) return;
    const body = { expectedVersion: run.plan.version, itemIds: [...this.selection()], reason };
    const path = '/plans/' + part(run.plan.id) + '/child-plans';
    void this.command.run(() => this.api.post<PlanView>(path, body), async child => {
      await this.router.navigate(['/plans', child.id]);
    });
  }
  protected allowed(run: RunView, action: Operation): boolean {
    return !!run.plan.contentHash && allows(run.plan.allowedActions, action);
  }
  protected canRequestRenewal(run: RunView): boolean {
    return run.plan.state === 'Paused' && !!run.plan.contentHash && allows(run.plan.allowedActions, 'approval-requests');
  }
  protected record(run: RunView, action: Operation, reason: string): void {
    if (!this.allowed(run, action)) return;
    void this.command.run(() => this.api.post<Page<RunItem>>(`/plans/${part(run.plan.id)}/${action}`, { expectedVersion: run.plan.version, reason }), () => this.refresh());
  }
}
