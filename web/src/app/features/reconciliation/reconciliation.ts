
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { MismatchView, PlanView, ReconciliationView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-reconciliation',
  imports: [RouterLink, ActionDialogComponent, BadgeComponent, FeedbackComponent, TableComponent],
  templateUrl: './reconciliation.html',
})
export class ReconciliationComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  protected readonly plan = new Resource<PlanView>();
  protected readonly rec = new Resource<ReconciliationView>();
  protected readonly rows = new PagedResource<MismatchView>();
  protected readonly id = signal('');
  protected readonly command = new Command();
  protected readonly selection = signal<ReadonlySet<string>>(new Set());
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('planId') ?? '');
      this.refresh();
    });
  }
  protected refresh(): void {
    const read = this.api.get<ReconciliationView>(`/plans/${part(this.id())}/reconciliation`);
    this.selection.set(new Set());
    void this.plan.refresh(() => this.api.get<PlanView>('/plans/' + part(this.id())));
    void this.rec.refresh(() => read);
    void this.rows.refresh(async () => {
      const result = await read;
      return { items: result.items ?? [], nextCursor: result.nextCursor == null ? null : String(result.nextCursor) };
    });
  }
  protected more(): void {
    void this.rows.append(async cursor => {
      const read = await this.api.get<ReconciliationView>(`/plans/${part(this.id())}/reconciliation`, { cursor });
      return { items: read.items ?? [], nextCursor: read.nextCursor == null ? null : String(read.nextCursor) };
    });
  }
  protected reconcile(plan: PlanView, reason: string): void {
    if (!allows(plan.allowedActions, 'reconcile')) return;
    void this.command.run(() => this.api.post<ReconciliationView>('/plans/' + part(plan.id) + '/reconciliation', {
      expectedVersion: plan.version, reason,
    }), () => this.refresh());
  }
  protected canReconcile(plan: PlanView): boolean { return allows(plan.allowedActions, 'reconcile'); }
  protected canSelect(view: ReconciliationView, item: MismatchView): boolean {
    return allows(view.allowedActions, 'child-plans') && !!item.itemId && item.state !== 'Unknown' && allows(item.allowedActions, 'child-plans');
  }
  protected select(item: MismatchView, event: Event): void {
    const view = this.rec.data();
    if (!view || !item.itemId || !this.canSelect(view, item)) return;
    const next = new Set(this.selection());
    if ((event.target as HTMLInputElement).checked) next.add(item.itemId); else next.delete(item.itemId);
    this.selection.set(next);
  }
  protected child(view: ReconciliationView, reason: string): void {
    if (!allows(view.allowedActions, 'child-plans') || !view.version || !this.selection().size) return;
    const params = { expectedVersion: view.version, itemIds: [...this.selection()], reason };
    void this.command.run(() => this.api.post<PlanView>(`/plans/${part(view.planId)}/child-plans`, params), async child => {
      await this.router.navigate(['/plans', child.id]);
    });
  }
}
