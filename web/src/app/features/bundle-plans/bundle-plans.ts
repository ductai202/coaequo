import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { BundleApprovalView, BundleCreateMember, BundleDependency, BundleItem, BundleMember, BundlePlanDetail, BundlePlanSummary, BusinessPolicyPin, ConnectionView, DatasetView, SnapshotView, TypedMappingListItem } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { BadgeComponent, FeedbackComponent } from '../../shared/feedback';
import { SourceMetadataComponent } from '../../shared/source-metadata';
import { validApprovalReason } from '../bundle-approvals/bundle-approval-rules';
import { samePolicy, validPolicy } from '../typed-mapping/typed-policy';

@Component({ selector: 'cq-bundle-plans', imports: [FormsModule, RouterLink, BadgeComponent, FeedbackComponent, SourceMetadataComponent], templateUrl: './bundle-plans.html' })
export class BundlePlansComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  private readonly router = inject(Router);
  protected readonly plans = new PagedResource<BundlePlanSummary>();
  protected readonly detail = new Resource<BundlePlanDetail>();
  protected readonly policy = new Resource<BusinessPolicyPin>();
  protected readonly connections = new PagedResource<ConnectionView>();
  protected readonly datasets = new PagedResource<DatasetView>();
  protected readonly mappings = new PagedResource<TypedMappingListItem>();
  protected readonly items = new PagedResource<BundleItem>();
  protected readonly dependencies = new PagedResource<BundleDependency>();
  protected readonly command = signal(new Command());
  protected readonly id = signal<string | null>(null);
  protected readonly entityLabels: Record<string, MessageKey> = { learner: 'entityLearners', course: 'entityCourses', enrollment: 'entityEnrollments' };
  protected readonly roleLabels: Record<string, MessageKey> = { write_input: 'bundleWriteInput', source_evidence: 'bundleSourceEvidence', target_evidence: 'bundleTargetEvidence' };
  protected readonly referenceLabels: Record<string, MessageKey> = { PlannedItem: 'bundlePlannedParent', VerifiedExternalLink: 'bundleVerifiedExternal', Unresolved: 'bundleUnresolvedParent' };
  protected readonly dependencyLabels: Record<string, MessageKey> = { WaitingForParent: 'bundleWaitingParent', Verified: 'bundleVerified', Blocked: 'bundleBlocked' };
  protected connectionId = '';
  protected selectedMappings = new Map<string, string>();
  protected selectedEvidence = new Set<string>();
  protected kind = '';
  protected state = '';
  protected readonly maxMembers = 12;
  protected readonly maxRows = 500;
  protected approvalReason = '';
  protected successorReason = '';
  protected selectedTransferItems = new Set<string>();
  protected successorMappings = new Map<string, string>();
  protected readonly validApprovalReason = validApprovalReason;
  private approvalOpener: HTMLElement | null = null;
  private successorOpener: HTMLElement | null = null;
  private epoch = 0;

  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('bundleId')); void this.refresh();
    });
  }
  protected engineer(): boolean {
    const actor = this.session.current();
    return !!actor && !actor.platform && actor.roles.includes('Engineer');
  }
  protected canCreate(): boolean { return this.engineer() && allows(this.session.current()?.allowedActions, 'plan-create'); }
  private authLost(status?: number): boolean { return status === 401 || status === 403 || status === 404; }
  private clearAll(): void {
    this.detail.data.set(null); this.policy.data.set(null); this.connections.data.set(null); this.datasets.data.set(null);
    this.mappings.data.set(null); this.plans.data.set(null); this.items.data.set(null); this.dependencies.data.set(null);
    this.connectionId = ''; this.selectedMappings.clear(); this.selectedEvidence.clear(); this.approvalReason = '';
    this.successorReason = ''; this.selectedTransferItems.clear(); this.successorMappings.clear();
  }
  private cleanErrors(): void {
    for (const resource of [this.plans, this.detail, this.policy, this.connections, this.datasets, this.mappings, this.items, this.dependencies]) resource.error.set(null);
  }
  protected async refresh(): Promise<void> {
    const epoch = ++this.epoch, id = this.id();
    this.command.set(new Command()); this.clearAll(); this.cleanErrors(); this.kind = ''; this.state = '';
    const requests: Promise<void>[] = [];
    if (this.engineer()) requests.push(this.policy.refresh(() => this.api.get<BusinessPolicyPin>('/typed-mappings/policy')));
    if (id) requests.push(this.detail.refresh(() => this.api.get<BundlePlanDetail>(`/bundle-plans/${part(id)}`)));
    else {
      requests.push(this.plans.refresh(() => this.api.get<Page<BundlePlanSummary>>('/bundle-plans')));
      if (this.canCreate()) requests.push(this.connections.refresh(() => this.api.sourcePage<ConnectionView>('/connections')),
        this.datasets.refresh(() => this.api.sourcePage<DatasetView>('/datasets')),
        this.mappings.refresh(() => this.api.sourcePage<TypedMappingListItem>('/typed-mappings')));
    }
    await Promise.all(requests);
    if (epoch !== this.epoch) return;
    const status = this.policy.error()?.status;
    if (status === 401 || status === 403 || [this.detail, this.plans, this.connections, this.datasets, this.mappings].some(r => this.authLost(r.error()?.status))) {
      this.clearAll(); return;
    }
    const plan = this.detail.data();
    if (id && plan?.id === id && this.hasResults(plan)) {
      await this.loadResults();
      if (epoch === this.epoch && this.canOfferSuccessor(plan)) {
        await this.mappings.refresh(() => this.api.sourcePage<TypedMappingListItem>('/typed-mappings'));
      }
    }
  }
  protected targets(): readonly ConnectionView[] {
    return (this.connections.data()?.items ?? []).filter(c => c.kind === 'LearnerSimulator' && c.status === 'Ready');
  }
  private isEligible(s: SnapshotView | null | undefined): s is SnapshotView {
    return !!s && s.status === 'Sealed' && !!s.sourceConnectionId && s.accepted > 0 &&
      Number.isSafeInteger(s.accepted) && Number.isSafeInteger(s.rejected) && s.rejected >= 0 &&
      Number.isSafeInteger(s.read) && s.read >= s.accepted && s.read >= s.rejected &&
      /^[a-f0-9]{64}$/.test(s.sha256 ?? '') && ['learner','course','enrollment'].includes(s.entityKind ?? '') &&
      ['LegacyTms','LegacyLms','TargetExport'].includes(s.sourceSystem ?? '');
  }
  protected sources(): readonly (DatasetView & { latestSnapshot: SnapshotView })[] {
    return (this.datasets.data()?.items ?? []).filter((d): d is DatasetView & { latestSnapshot: SnapshotView } =>
      this.isEligible(d.latestSnapshot) && d.latestSnapshot.datasetId === d.id && d.latestSnapshot.sourceConnectionId === d.sourceConnectionId);
  }
  protected mappingOptions(s: SnapshotView): readonly TypedMappingListItem[] {
    if (s.sourceSystem !== 'LegacyTms') return [];
    return (this.mappings.data()?.items ?? []).filter(m => m.snapshotId === s.id && m.entityKind === s.entityKind &&
      m.status === 'Published' && Number.isSafeInteger(m.publishedVersion) && m.publishedVersion === m.revision &&
      (m.publishedVersion ?? 0) > 0 && samePolicy(m.policy, this.policy.data()));
  }
  protected chooseMapping(datasetId: string, value: string): void {
    const row = this.sources().find(d => d.id === datasetId);
    if (!value) this.selectedMappings.delete(datasetId);
    else if (row && this.mappingOptions(row.latestSnapshot).some(m => m.id === value)) this.selectedMappings.set(datasetId, value);
  }
  protected chooseEvidence(datasetId: string, checked: boolean): void {
    const row = this.sources().find(d => d.id === datasetId);
    if (!checked) this.selectedEvidence.delete(datasetId);
    else if (row && ['LegacyLms','TargetExport'].includes(row.latestSnapshot.sourceSystem ?? '')) this.selectedEvidence.add(datasetId);
  }
  protected selected(): readonly { member: BundleCreateMember; rows: number }[] {
    const result: { member: BundleCreateMember; rows: number }[] = [];
    for (const row of this.sources()) {
      const s = row.latestSnapshot, mapping = this.mappingOptions(s).find(m => m.id === this.selectedMappings.get(row.id));
      const rows = s.read;
      if (mapping?.publishedVersion) result.push({ member: { snapshotId: s.id, mappingId: mapping.id, mappingVersion: mapping.publishedVersion }, rows });
      else if (this.selectedEvidence.has(row.id) && ['LegacyLms','TargetExport'].includes(s.sourceSystem ?? '')) result.push({ member: { snapshotId: s.id }, rows });
    }
    return result;
  }
  protected countRows(): number { return this.selected().reduce((total, row) => total + row.rows, 0); }
  protected overLimit(): boolean { return this.selected().length > this.maxMembers || this.countRows() > this.maxRows; }
  protected canPrepare(): boolean {
    return this.canCreate() && validPolicy(this.policy.data()) && !this.policy.loading() && !this.policy.error() &&
      !this.connections.error() && !this.datasets.error() && !this.mappings.error();
  }
  protected validSelection(): boolean {
    const selected = this.selected();
    return this.canPrepare() && !this.connections.loading() && !this.datasets.loading() && !this.mappings.loading() &&
      this.targets().some(t => t.id === this.connectionId) && selected.some(s => !!s.member.mappingId) &&
      selected.length === this.selectedMappings.size + this.selectedEvidence.size &&
      new Set(selected.map(s => s.member.snapshotId)).size === selected.length && !this.overLimit() && !this.command().busy();
  }
  protected async create(): Promise<void> {
    const pin = this.policy.data(), cmd = this.command(), epoch = this.epoch;
    if (!this.validSelection() || !validPolicy(pin)) return;
    const body = { targetConnectionId: this.connectionId, policyRevisionId: pin.revisionId, policyRevision: pin.revision,
      policyDigest: pin.digest, members: this.selected().map(s => s.member) };
    await cmd.run(() => this.api.post<BundlePlanDetail>('/bundle-plans', body), async result => {
      if (epoch === this.epoch) await this.router.navigate(['/bundle-plans', result.id]);
    });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  protected async more(kind: 'plans' | 'connections' | 'datasets' | 'mappings'): Promise<void> {
    const epoch = this.epoch;
    switch (kind) {
      case 'plans': await this.plans.append(cursor => this.api.get<Page<BundlePlanSummary>>('/bundle-plans', { cursor })); break;
      case 'connections': await this.connections.append(cursor => this.api.sourcePage<ConnectionView>('/connections', cursor)); break;
      case 'datasets': await this.datasets.append(cursor => this.api.sourcePage<DatasetView>('/datasets', cursor)); break;
      case 'mappings': await this.mappings.append(cursor => this.api.sourcePage<TypedMappingListItem>('/typed-mappings', cursor)); break;
    }
    if (epoch === this.epoch && this.authLost(this[kind].error()?.status)) this.clearAll();
  }
  protected stale(plan: BundlePlanSummary): boolean {
    const pin = this.policy.data();
    return plan.isStale !== false || (this.engineer() && !!pin && !samePolicy(
      { revisionId: plan.policyRevisionId, revision: plan.policyRevision, digest: plan.policyDigest }, pin));
  }
  protected canValidate(plan: BundlePlanDetail): boolean {
    return this.engineer() && plan.planShape === 2 && plan.id === this.id() && plan.state === 'Draft' && !this.stale(plan) &&
      validPolicy(this.policy.data()) && !this.policy.loading() && !this.policy.error() &&
      Number.isSafeInteger(plan.version) && plan.version > 0 && allows(plan.allowedActions, 'validate');
  }
  protected async validate(plan: BundlePlanDetail): Promise<void> {
    const epoch = this.epoch, cmd = this.command();
    if (!this.canValidate(plan) || cmd.busy()) return;
    await cmd.run(() => this.api.post<BundlePlanDetail>(`/bundle-plans/${part(plan.id)}/validate`, { expectedVersion: plan.version }), async updated => {
      if (epoch !== this.epoch || updated.id !== this.id()) return;
      await this.detail.refresh(async () => updated);
      if (updated.state === 'Validated') await this.loadResults();
    });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  protected hasResults(plan: BundlePlanSummary): boolean {
    return ['Validated','AwaitingApproval','Approved','Rejected'].includes(plan.state);
  }
  protected canRequestApproval(plan: BundlePlanDetail): boolean {
    return this.engineer() && plan.planShape === 2 && plan.id === this.id() && plan.state === 'Validated' && !this.stale(plan) &&
      validPolicy(this.policy.data()) && !this.policy.loading() && !this.policy.error() && !plan.approvalId &&
      Number.isSafeInteger(plan.version) && plan.version > 0 && Number.isSafeInteger(plan.eligible) && plan.eligible > 0 &&
      /^[a-f0-9]{64}$/.test(plan.contentHash ?? '') && /^[a-f0-9]{64}$/.test(plan.manifestHash ?? '') &&
      allows(plan.allowedActions,'approval-requests');
  }
  protected openApproval(plan: BundlePlanDetail, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.canRequestApproval(plan) || this.command().busy()) return;
    this.approvalReason = ''; this.approvalOpener = opener; dialog.showModal();
  }
  protected restoreApprovalFocus(): void { this.approvalOpener?.focus(); this.approvalOpener = null; }
  protected async requestApproval(plan: BundlePlanDetail, dialog: HTMLDialogElement): Promise<void> {
    const epoch = this.epoch, cmd = this.command();
    if (!this.canRequestApproval(plan) || !validApprovalReason(this.approvalReason) || cmd.busy()) return;
    const body = { expectedPlanVersion: plan.version, contentHash: plan.contentHash, reason: this.approvalReason.trim() };
    dialog.close();
    await cmd.run(() => this.api.post<BundleApprovalView>(`/bundle-plans/${part(plan.id)}/approval-requests`,body), async result => {
      if (epoch === this.epoch) await this.router.navigate(['/bundle-approvals',result.id]);
    });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  protected canOfferSuccessor(plan: BundlePlanDetail): boolean {
    const pin = this.policy.data();
    return this.engineer() && plan.planShape === 2 && plan.id === this.id() &&
      ['Validated', 'AwaitingApproval', 'Approved'].includes(plan.state) &&
      validPolicy(pin) && !this.policy.loading() && !this.policy.error() &&
      pin.revision > plan.policyRevision && pin.revisionId !== plan.policyRevisionId;
  }
  protected transferableItems(): readonly BundleItem[] {
    return (this.items.data()?.items ?? []).filter(i => i.state === 'Pending');
  }
  protected writeMembers(plan: BundlePlanDetail): readonly BundleMember[] {
    return plan.members.filter(m => m.inputRole === 'write_input');
  }
  protected successorMappingOptions(member: BundleMember): readonly TypedMappingListItem[] {
    return (this.mappings.data()?.items ?? []).filter(m => m.snapshotId === member.snapshotId &&
      m.entityKind === member.entityKind && m.status === 'Published' &&
      Number.isSafeInteger(m.publishedVersion) && m.publishedVersion === m.revision &&
      (m.publishedVersion ?? 0) > 0 && samePolicy(m.policy, this.policy.data()));
  }
  protected toggleTransferItem(itemId: string, checked: boolean): void {
    if (checked) this.selectedTransferItems.add(itemId); else this.selectedTransferItems.delete(itemId);
  }
  protected chooseSuccessorMapping(snapshotId: string, mappingId: string): void {
    if (!mappingId) this.successorMappings.delete(snapshotId); else this.successorMappings.set(snapshotId, mappingId);
  }
  protected canSubmitSuccessor(plan: BundlePlanDetail): boolean {
    if (!this.canOfferSuccessor(plan) || this.command().busy() || this.selectedTransferItems.size === 0) return false;
    const available = new Set(this.transferableItems().map(i => i.id));
    if ([...this.selectedTransferItems].some(id => !available.has(id))) return false;
    return this.writeMembers(plan).every(m => {
      const chosen = this.successorMappings.get(m.snapshotId);
      return !!chosen && this.successorMappingOptions(m).some(opt => opt.id === chosen);
    });
  }
  protected openSuccessor(plan: BundlePlanDetail, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.canSubmitSuccessor(plan)) return;
    this.successorReason = ''; this.successorOpener = opener; dialog.showModal();
  }
  protected restoreSuccessorFocus(): void { this.successorOpener?.focus(); this.successorOpener = null; }
  private async computeFingerprint(payload: string): Promise<string> {
    if (globalThis.crypto?.subtle) {
      const bytes = new TextEncoder().encode(payload);
      const hash = await globalThis.crypto.subtle.digest('SHA-256', bytes);
      return Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, '0')).join('');
    }
    let acc = 0x811c9dc5;
    for (let i = 0; i < payload.length; i++) acc = Math.imul(acc ^ payload.charCodeAt(i), 0x01000193) >>> 0;
    return acc.toString(16).padStart(8, '0').repeat(8);
  }
  protected async createSuccessor(plan: BundlePlanDetail, dialog: HTMLDialogElement): Promise<void> {
    const pin = this.policy.data(), epoch = this.epoch, cmd = this.command();
    if (!this.canSubmitSuccessor(plan) || !validPolicy(pin) || !validApprovalReason(this.successorReason)) return;
    const selectedItemIds = [...this.selectedTransferItems].sort();
    const mappings = this.writeMembers(plan).map(m => {
      const opt = this.successorMappingOptions(m).find(o => o.id === this.successorMappings.get(m.snapshotId))!;
      return { snapshotId: m.snapshotId, mappingId: opt.id, mappingVersion: opt.publishedVersion! };
    }).sort((a, b) => a.snapshotId.localeCompare(b.snapshotId));
    const reason = this.successorReason.trim();
    const requestFingerprint = await this.computeFingerprint(JSON.stringify({
      predecessor: plan.id, version: plan.version, policy: pin, selectedItemIds, mappings, reason,
    }));
    const body = {
      expectedPlanVersion: plan.version, requestFingerprint, selectedItemIds,
      policyRevisionId: pin.revisionId, policyRevision: pin.revision, policyDigest: pin.digest, mappings, reason,
    };
    dialog.close();
    await cmd.run(() => this.api.post<BundlePlanDetail>(`/bundle-plans/${part(plan.id)}/successors`, body), async created => {
      if (epoch === this.epoch) await this.router.navigate(['/bundle-plans', created.id]);
    });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  private handleCommand(cmd: Command): void {
    if (cmd !== this.command()) return;
    const status = cmd.error()?.status;
    if (this.authLost(status) || status === 409 || status === 412) this.clearAll();
  }
  private itemQuery(cursor?: string): Record<string,string> {
    const params: Record<string,string> = {};
    if (this.kind) params['kind'] = this.kind;
    if (this.state) params['state'] = this.state;
    if (cursor) params['cursor'] = cursor;
    return params;
  }
  private resultsId(): string | null {
    const plan = this.detail.data();
    return plan && this.hasResults(plan) && plan.id === this.id() ? plan.id : null;
  }
  private scrubDeniedResults(epoch: number): void {
    if (epoch === this.epoch && (this.authLost(this.items.error()?.status) || this.authLost(this.dependencies.error()?.status))) this.clearAll();
  }
  private async loadResults(): Promise<void> {
    const id = this.resultsId(), epoch = this.epoch;
    if (!id) return;
    await Promise.all([
      this.items.refresh(() => this.api.get<Page<BundleItem>>(`/bundle-plans/${part(id)}/items`, this.itemQuery())),
      this.dependencies.refresh(() => this.api.get<Page<BundleDependency>>(`/bundle-plans/${part(id)}/dependencies`)),
    ]);
    this.scrubDeniedResults(epoch);
  }
  protected async filter(kind: 'kind' | 'state', value: string): Promise<void> {
    const id = this.resultsId(), epoch = this.epoch;
    if (!id) return;
    if (kind === 'kind') this.kind = value; else this.state = value;
    await this.items.refresh(() => this.api.get<Page<BundleItem>>(`/bundle-plans/${part(id)}/items`, this.itemQuery()));
    this.scrubDeniedResults(epoch);
  }
  protected async moreResults(kind: 'items' | 'dependencies'): Promise<void> {
    const id = this.resultsId(), epoch = this.epoch;
    if (!id) return;
    if (kind === 'items') await this.items.append(cursor => this.api.get<Page<BundleItem>>(`/bundle-plans/${part(id)}/items`, this.itemQuery(cursor)));
    else await this.dependencies.append(cursor => this.api.get<Page<BundleDependency>>(`/bundle-plans/${part(id)}/dependencies`, { cursor }));
    this.scrubDeniedResults(epoch);
  }
}
