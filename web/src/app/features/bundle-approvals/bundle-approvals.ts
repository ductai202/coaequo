import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { BundleApprovalSummary, BundleApprovalView, BundleApprovalScopeItem, BusinessPolicyPin } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { FeedbackComponent } from '../../shared/feedback';
import { validApprovalReason } from './bundle-approval-rules';
import { samePolicy, validPolicy } from '../typed-mapping/typed-policy';

type Decision = 'approve' | 'reject';
const digest = (value: string | null | undefined): boolean => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);

@Component({
  selector: 'cq-bundle-approvals',
  imports: [FormsModule, RouterLink, FeedbackComponent],
  templateUrl: './bundle-approvals.html',
})
export class BundleApprovalsComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly session = inject(SessionApi);
  protected readonly id = signal<string | null>(null);
  protected readonly list = new PagedResource<BundleApprovalSummary>();
  protected readonly detail = new Resource<BundleApprovalView>();
  protected readonly policy = new Resource<BusinessPolicyPin>();
  protected readonly change = signal(new Command());
  protected readonly validReason = validApprovalReason;
  protected readonly entityLabels: Record<string, MessageKey> = { learner: 'entityLearners', course: 'entityCourses', enrollment: 'entityEnrollments' };
  protected reason = '';
  protected renewReason = '';
  protected decision: Decision | '' = '';
  private opener: HTMLElement | null = null;
  private epoch = 0;

  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('approvalId')); void this.refresh();
    });
  }

  protected approver(): boolean {
    const actor = this.session.current();
    return !!actor && !actor.platform && actor.roles.includes('Approver');
  }

  protected engineer(): boolean {
    const actor = this.session.current();
    return !!actor && !actor.platform && actor.roles.includes('Engineer');
  }

  protected expired(item: BundleApprovalSummary): boolean {
    const epoch = typeof item.expiresAt === 'string' ? Date.parse(item.expiresAt) : Number.NaN;
    return item.state === 'Pending' && (!Number.isFinite(epoch) || epoch <= Date.now());
  }

  protected expiredAny(item: BundleApprovalSummary): boolean {
    const epoch = typeof item.expiresAt === 'string' ? Date.parse(item.expiresAt) : Number.NaN;
    return (item.state === 'Pending' || item.state === 'Approved') && (!Number.isFinite(epoch) || epoch <= Date.now());
  }

  protected stale(item: BundleApprovalSummary): boolean {
    const current = this.policy.data();
    return item.isStale !== false || this.expired(item) || (item.state === 'Pending' && this.approver() && !!current &&
      !samePolicy({ revisionId: item.policyRevisionId, revision: item.policyRevision, digest: item.policyDigest }, current));
  }

  private authLost(status?: number): boolean { return status === 401 || status === 403 || status === 404; }

  private scrub(): void {
    this.detail.data.set(null); this.list.data.set(null); this.policy.data.set(null);
    this.reason = ''; this.renewReason = ''; this.decision = '';
  }

  protected async refresh(): Promise<void> {
    const epoch = ++this.epoch, id = this.id();
    this.scrub(); this.change.set(new Command()); this.list.error.set(null); this.detail.error.set(null); this.policy.error.set(null);
    if (!id) {
      await this.list.refresh(() => this.api.get<Page<BundleApprovalSummary>>('/bundle-approvals'));
    } else {
      const requests = [this.detail.refresh(() => this.api.get<BundleApprovalView>(`/bundle-approvals/${part(id)}`))];
      if (this.approver()) requests.push(this.policy.refresh(() => this.api.get<BusinessPolicyPin>('/typed-mappings/policy')));
      await Promise.all(requests);
    }
    if (epoch !== this.epoch) return;
    const policyStatus = this.policy.error()?.status;
    if (policyStatus === 401 || policyStatus === 403 || this.authLost(this.list.error()?.status) || this.authLost(this.detail.error()?.status)) this.scrub();
  }

  protected async more(): Promise<void> {
    const epoch = this.epoch;
    await this.list.append(cursor => this.api.get<Page<BundleApprovalSummary>>('/bundle-approvals', { cursor }));
    if (epoch === this.epoch && this.authLost(this.list.error()?.status)) this.scrub();
  }

  protected groups(item: BundleApprovalView): readonly { key: string; label: MessageKey; items: readonly BundleApprovalScopeItem[] }[] {
    const scope = Array.isArray(item.scopeItems) ? item.scopeItems : [];
    return [
      { key: 'included', label: 'bundleApprovalIncluded', items: scope.filter(row => row.state === 'Pending') },
      { key: 'excluded', label: 'bundleApprovalExcluded', items: scope.filter(row => row.state !== 'Pending') },
    ];
  }

  private validScope(item: BundleApprovalView): boolean {
    if (!Array.isArray(item.scopeItems) || !Number.isSafeInteger(item.eligible) || item.eligible <= 0 ||
        !digest(item.contentHash) || !digest(item.manifestHash) || !digest(item.scopeHash) || !item.namespaceId || !item.targetConnectionId ||
        !Number.isSafeInteger(item.planVersion) || item.planVersion <= 0 || !Number.isSafeInteger(item.approvalVersion) || item.approvalVersion <= 0) return false;
    const pending = item.scopeItems.filter(row => row.state === 'Pending');
    return pending.length === item.eligible && new Set(item.scopeItems.map(row => row.itemId)).size === item.scopeItems.length &&
      pending.every(row => !!row.itemId && !!row.memberId && Number.isSafeInteger(row.sourceRow) && row.sourceRow > 0 &&
        digest(row.logicalDigest) && (row.operation === 'create' || row.operation === 'update'));
  }

  protected allowed(item: BundleApprovalView, action: Decision): boolean {
    const actor = this.session.current();
    return this.approver() && !!actor && !!item.requesterId && !!item.creatorId && actor.actorId !== item.requesterId &&
      actor.actorId !== item.creatorId && item.id === this.id() && item.state === 'Pending' && item.planState === 'AwaitingApproval' &&
      !item.reviewerId && !this.stale(item) && this.validScope(item) && validPolicy(this.policy.data()) &&
      !this.policy.loading() && !this.policy.error() && allows(item.allowedActions, action);
  }

  protected canRenew(item: BundleApprovalView): boolean {
    return this.engineer() && item.id === this.id() && item.isStale === false &&
      (item.state === 'Pending' || item.state === 'Approved') &&
      (item.planState === 'AwaitingApproval' || item.planState === 'Approved') &&
      this.expiredAny(item) && this.validScope(item) && allows(item.allowedActions, 'renew');
  }

  protected open(item: BundleApprovalView, action: Decision, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.allowed(item, action) || this.change().busy()) return;
    this.decision = action; this.reason = ''; this.opener = opener; dialog.showModal();
  }

  protected openRenew(item: BundleApprovalView, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.canRenew(item) || this.change().busy()) return;
    this.renewReason = ''; this.opener = opener; dialog.showModal();
  }

  protected restoreFocus(): void { this.opener?.focus(); this.opener = null; }

  protected async decide(item: BundleApprovalView, dialog: HTMLDialogElement): Promise<void> {
    const action = this.decision, epoch = this.epoch, cmd = this.change();
    if (!action || !this.allowed(item, action) || !validApprovalReason(this.reason) || cmd.busy()) return;
    const body = { expectedPlanVersion: item.planVersion, expectedApprovalVersion: item.approvalVersion, contentHash: item.contentHash, decision: action, reason: this.reason.trim() };
    dialog.close();
    await cmd.run(() => this.api.post<BundleApprovalView>(`/bundle-approvals/${part(item.id)}/decision`, body), async updated => {
      if (epoch !== this.epoch || updated.id !== this.id()) return;
      this.reason = ''; this.decision = '';
      await this.detail.refresh(async () => updated);
    });
    if (epoch !== this.epoch) return;
    const status = cmd.error()?.status;
    if (this.authLost(status) || status === 409 || status === 412) this.scrub();
  }

  protected async renew(item: BundleApprovalView, dialog: HTMLDialogElement): Promise<void> {
    const epoch = this.epoch, cmd = this.change();
    if (!this.canRenew(item) || !validApprovalReason(this.renewReason) || cmd.busy()) return;
    const body = { expectedPlanVersion: item.planVersion, expectedApprovalVersion: item.approvalVersion, contentHash: item.contentHash, reason: this.renewReason.trim() };
    dialog.close();
    await cmd.run(() => this.api.post<BundleApprovalView>(`/bundle-approvals/${part(item.id)}/renewals`, body), async created => {
      if (epoch !== this.epoch) return;
      this.renewReason = '';
      await this.router.navigate(['/bundle-approvals', created.id]);
    });
    if (epoch !== this.epoch) return;
    const status = cmd.error()?.status;
    if (this.authLost(status) || status === 409 || status === 412) this.scrub();
  }
}
