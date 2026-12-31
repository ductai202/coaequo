
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { ApprovalView, ConnectionView, MappingView, PlanView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-plans',
  imports: [FormsModule, RouterLink, ActionDialogComponent, BadgeComponent, FeedbackComponent, TableComponent],
  templateUrl: './plans.html',
})
export class PlansComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(SessionApi);
  protected readonly plans = new PagedResource<PlanView>();
  protected readonly plan = new Resource<PlanView>();
  protected readonly mappings = new PagedResource<MappingView>();
  protected readonly preferredMapping = new Resource<MappingView>();
  protected readonly connections = new PagedResource<ConnectionView>();
  protected readonly command = new Command();
  protected readonly id = signal<string | null>(null);
  protected mappingId = '';
  protected connectionId = '';

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.mappingId = params.get('mappingId') ?? '';
      if (this.mappingId) void this.preferredMapping.refresh(() => this.api.get<MappingView>(`/mappings/${part(this.mappingId)}`));
    });
    this.route.paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('planId'));
      this.refresh();
    });
  }
  protected refresh(): void {
    const id = this.id();
    if (id) {
      void this.plan.refresh(() => this.api.get<PlanView>(`/plans/${part(id)}`));
    } else {
      void this.plans.refresh(() => this.api.get<Page<PlanView>>('/plans'));
      if (this.canCreate()) {
        void this.mappings.refresh(() => this.api.sourcePage<MappingView>('/mappings'));
        void this.connections.refresh(() => this.api.sourcePage<ConnectionView>('/connections'));
      }
    }
  }
  protected more(kind: 'plans' | 'mappings' | 'connections'): void {
    if (kind === 'plans') void this.plans.append(cursor => this.api.get<Page<PlanView>>('/plans', { cursor }));
    if (kind === 'mappings') void this.mappings.append(cursor => this.api.sourcePage<MappingView>('/mappings', cursor));
    if (kind === 'connections') void this.connections.append(cursor => this.api.sourcePage<ConnectionView>('/connections', cursor));
  }
  protected canCreate(): boolean { return allows(this.session.current()?.allowedActions, 'plan-create'); }
  protected allowed(plan: PlanView, action: string): boolean { return allows(plan.allowedActions, action); }
  protected mappingChoices(): readonly MappingView[] {
    const items = this.mappings.data()?.items ?? [];
    const preferred = this.preferredMapping.data();
    return (preferred && !items.some(item => item.id === preferred.id) ? [preferred, ...items] : items).filter(item => !!item.publishedVersion);
  }
  protected create(): void {
    if (!this.canCreate()) return;
    const mapping = this.mappingChoices().find(row => row.id === this.mappingId);
    const connection = this.connections.data()?.items.find(row => row.id === this.connectionId && row.kind === 'LearnerSimulator');
    if (!mapping?.publishedVersion || !connection) return;
    const payload = {
      snapshotId: mapping.snapshotId, mappingId: mapping.id,
      mappingVersion: mapping.publishedVersion, targetConnectionId: connection.id,
    };
    void this.command.run(() => this.api.post<PlanView>('/plans', payload), async plan => {
      await this.router.navigate(['/plans', plan.id]);
    });
  }
  protected validate(plan: PlanView): void {
    if (!this.allowed(plan, 'validate')) return;
    void this.command.run(() => this.api.post<PlanView>(`/plans/${part(plan.id)}/validate`, { expectedVersion: plan.version }), () => this.refresh());
  }
  protected requestApproval(plan: PlanView, reason: string): void {
    if (!plan.contentHash || !this.allowed(plan, 'approval-requests')) return;
    void this.command.run(() => this.api.post<ApprovalView>(`/plans/${part(plan.id)}/approval-requests`, { expectedVersion: plan.version, reason }), async request => {
      if (request?.id) await this.router.navigate(['/approvals', request.id]);
      else this.refresh();
    });
  }
}
