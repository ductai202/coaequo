
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { ApprovalView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-approvals',
  imports: [RouterLink, BadgeComponent, FeedbackComponent, TableComponent, ActionDialogComponent],
  templateUrl: './approvals.html',
})
export class ApprovalsComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly list = new PagedResource<ApprovalView>();
  protected readonly detail = new Resource<ApprovalView>();
  protected readonly change = new Command();
  protected readonly id = signal<string | null>(null);
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('approvalId'));
      this.refresh();
    });
  }
  protected refresh(): void {
    const id = this.id();
    if (id) void this.detail.refresh(() => this.api.get<ApprovalView>(`/approvals/${part(id)}`));
    else void this.list.refresh(() => this.api.get<Page<ApprovalView>>('/approvals'));
  }
  protected more(): void { void this.list.append(cursor => this.api.get<Page<ApprovalView>>('/approvals', { cursor })); }
  protected allowed(item: ApprovalView, action: 'approve' | 'reject'): boolean {
    const actor = this.session.current();
    return !!actor && !!item.requesterId && !!item.contentHash && item.state === 'Pending' && actor.actorId !== item.requesterId && allows(item.allowedActions, action);
  }
  protected decide(item: ApprovalView, decision: 'approve' | 'reject', reason: string): void {
    if (!this.allowed(item, decision)) return;
    void this.change.run(() => this.api.post<ApprovalView>(`/approvals/${part(item.id)}/decision`, { expectedVersion: item.version, decision, reason }), () => this.refresh());
  }
}
