import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { combineLatest, distinctUntilChanged, map as project } from 'rxjs';
import { ApiClient, part } from '../../core/api-client';
import { BusinessPolicyPin, MappingDecision, MappingField, MappingPreview, ProfileView, TypedMappingListItem, TypedMappingView } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { BadgeComponent, FeedbackComponent } from '../../shared/feedback';
import { SourceMetadataComponent } from '../../shared/source-metadata';
import { samePolicy, validPolicy, writableProfile } from './typed-policy';
import { canonicalCandidate, supportedField } from './typed-rule';

@Component({
  selector: 'cq-typed-mapping',
  imports: [FormsModule, RouterLink, BadgeComponent, FeedbackComponent, SourceMetadataComponent],
  templateUrl: './typed-mapping.html',
})
export class TypedMappingComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  private readonly router = inject(Router);
  protected readonly currentPolicy = new Resource<BusinessPolicyPin>();
  protected readonly list = new PagedResource<TypedMappingListItem>();
  protected readonly detail = new Resource<TypedMappingView>();
  protected readonly profile = new Resource<ProfileView>();
  protected readonly sample = new Resource<MappingPreview>();
  protected readonly command = signal(new Command());
  protected readonly id = signal<string | null>(null);
  protected readonly snapshot = signal<string | null>(null);
  protected readonly selected = signal('');
  protected readonly sampleKey = signal('');
  protected readonly validPolicy = validPolicy;
  protected readonly samePolicy = samePolicy;
  protected readonly writableProfile = writableProfile;
  protected readonly candidate = canonicalCandidate;
  protected readonly supportedField = supportedField;
  protected readonly entries = Object.entries;
  protected readonly entityLabels: Record<string, MessageKey> = { learner: 'entityLearners', course: 'entityCourses', enrollment: 'entityEnrollments' };
  protected readonly decisionLabels: Record<MappingDecision, MessageKey> = { Accept: 'typedAccept', Change: 'typedChange', Reject: 'typedReject', Defer: 'typedDefer' };
  protected name = '';
  protected reason = '';
  protected decision: MappingDecision | '' = '';
  protected publishReason = '';
  private opener: HTMLElement | null = null;
  private epoch = 0;

  constructor() {
    const route = inject(ActivatedRoute);
    combineLatest([route.paramMap, route.queryParamMap]).pipe(
      project(([params, query]) => ({ id: params.get('mappingId'), snapshot: params.get('mappingId') ? null : query.get('snapshotId') })),
      distinctUntilChanged((a, b) => a.id === b.id && a.snapshot === b.snapshot), takeUntilDestroyed(),
    ).subscribe(({ id, snapshot }) => {
      this.id.set(id); this.snapshot.set(snapshot); this.name = '';
      void this.refresh();
    });
  }
  protected engineer(): boolean {
    const actor = this.session.current();
    return !!actor && !actor.platform && actor.roles.includes('Engineer');
  }
  protected canCreate(): boolean {
    const profile = this.profile.data();
    return this.engineer() && allows(this.session.current()?.allowedActions, 'mapping-create') &&
      !this.profile.loading() && !!profile && profile.snapshot.id === this.snapshot() && writableProfile(profile) &&
      !this.currentPolicy.loading() && validPolicy(this.currentPolicy.data()) && !this.currentPolicy.error();
  }
  private authLost(status?: number): boolean { return status === 401 || status === 403 || status === 404; }
  private scrub(): void {
    this.detail.data.set(null); this.list.data.set(null); this.profile.data.set(null); this.currentPolicy.data.set(null);
    this.name = ''; this.selected.set(''); this.resetDraft();
  }
  private resetDraft(): void { this.decision = ''; this.reason = ''; this.publishReason = ''; this.sampleKey.set(''); this.sample.data.set(null); }
  protected async refresh(): Promise<void> {
    const epoch = ++this.epoch;
    this.selected.set(''); this.resetDraft(); this.sample.error.set(null); this.command.set(new Command());
    const id = this.id(), snapshot = this.snapshot();
    this.detail.data.set(null); this.list.data.set(null); this.profile.data.set(null); this.currentPolicy.data.set(null);
    const tasks: Promise<void>[] = [];
    if (this.engineer()) tasks.push(this.currentPolicy.refresh(() => this.api.get<BusinessPolicyPin>('/typed-mappings/policy')));
    if (id) tasks.push(this.detail.refresh(() => this.api.get<TypedMappingView>(`/typed-mappings/${part(id)}`)));
    else {
      tasks.push(this.list.refresh(() => this.api.sourcePage<TypedMappingListItem>('/typed-mappings')));
      if (snapshot && this.engineer()) tasks.push(this.profile.refresh(() => this.api.get<ProfileView>(`/snapshots/${part(snapshot)}/profile`)));
    }
    await Promise.all(tasks);
    if (epoch !== this.epoch) return;
    const policyStatus = this.currentPolicy.error()?.status;
    if (policyStatus === 401 || policyStatus === 403 || this.authLost(this.detail.error()?.status) || this.authLost(this.list.error()?.status) || this.authLost(this.profile.error()?.status))
      this.scrub();
  }
  protected async more(): Promise<void> {
    await this.list.append(cursor => this.api.sourcePage<TypedMappingListItem>('/typed-mappings', cursor));
    if (this.authLost(this.list.error()?.status)) this.scrub();
  }
  protected async create(): Promise<void> {
    const pin = this.currentPolicy.data(), snapshotId = this.snapshot(), cmd = this.command(), epoch = this.epoch;
    const name = this.name.trim();
    if (!this.canCreate() || !validPolicy(pin) || !snapshotId || !name || name.length > 120) return;
    await cmd.run(() => this.api.post<TypedMappingView>('/typed-mappings', { snapshotId, name, expectedPolicy: pin }),
      async result => { if (epoch === this.epoch) await this.router.navigate(['/typed-mappings', result.id]); });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  protected canEdit(map: TypedMappingView): boolean {
    return this.engineer() && map.id === this.id() && map.sourceSystem === 'LegacyTms' && map.status === 'Draft' &&
      !this.currentPolicy.loading() && !this.currentPolicy.error() && samePolicy(map.policy, this.currentPolicy.data()) &&
      Number.isSafeInteger(map.revision) && map.revision > 0 && allows(map.allowedActions, 'decisions');
  }
  protected canPublish(map: TypedMappingView): boolean {
    return this.canEdit(map) && allows(map.allowedActions, 'publish');
  }
  protected select(field: MappingField): void {
    this.selected.set(field.targetField); this.resetDraft(); this.sample.error.set(null);
  }
  protected field(map: TypedMappingView): MappingField | null {
    return map.fields.find(field => field.targetField === this.selected() && supportedField(map, field)) ?? null;
  }
  protected evidence(field: MappingField): readonly string[] {
    const e = field.suggestion?.evidence;
    return typeof e === 'string' ? [e] : e ?? [];
  }
  protected key(map: TypedMappingView, field: MappingField): string { return [map.id, map.revision, field.targetField].join(':'); }
  protected async preview(map: TypedMappingView, field: MappingField): Promise<void> {
    const epoch = this.epoch;
    if (map.id !== this.id() || !supportedField(map, field)) return;
    this.sampleKey.set(this.key(map, field));
    await this.sample.refresh(() => this.api.get<MappingPreview>(`/typed-mappings/${part(map.id)}/versions/${part(String(map.revision))}/fields/${part(field.targetField)}/preview`));
    if (epoch !== this.epoch) return;
    const status = this.sample.error()?.status;
    if (this.authLost(status) || status === 409 || status === 412) this.scrub();
  }
  protected validReason(reason: string): boolean {
    const text = reason.trim();
    return !!text && text.length <= 256 && !/[\u0000-\u001f\u007f-\u009f]/u.test(text);
  }
  protected validDecision(map: TypedMappingView, field: MappingField): boolean {
    return this.canEdit(map) && supportedField(map, field) && !this.command().busy() &&
      this.validReason(this.reason) && (this.decision === 'Reject' || this.decision === 'Defer' ||
        ((this.decision === 'Accept' || this.decision === 'Change') && !!canonicalCandidate(map, field)));
  }
  private async update(map: TypedMappingView, path: string, body: unknown): Promise<void> {
    const epoch = this.epoch, cmd = this.command();
    await cmd.run(() => this.api.post<TypedMappingView>(`/typed-mappings/${part(map.id)}/${path}`, body), async updated => {
      if (epoch !== this.epoch || this.id() !== updated.id) return;
      this.resetDraft();
      await this.detail.refresh(async () => updated);
    });
    if (epoch === this.epoch) this.handleCommand(cmd);
  }
  private handleCommand(cmd: Command): void {
    if (cmd !== this.command()) return;
    const status = cmd.error()?.status;
    if (this.authLost(status) || status === 409 || status === 412) this.scrub();
  }
  protected save(map: TypedMappingView, field: MappingField): void {
    if (!this.validDecision(map, field)) return;
    const pipeline = canonicalCandidate(map, field);
    const body = { targetField: field.targetField, decision: this.decision, expectedVersion: map.revision, reason: this.reason.trim(),
      ...(this.decision === 'Change' && pipeline ? { pipeline } : {}) };
    void this.update(map, 'decisions', body);
  }
  protected reviewPublish(map: TypedMappingView, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.canPublish(map) || this.command().busy()) return;
    this.publishReason = ''; this.opener = opener; dialog.showModal();
  }
  protected restoreFocus(): void { this.opener?.focus(); this.opener = null; }
  protected publish(map: TypedMappingView, dialog: HTMLDialogElement): void {
    const pin = this.currentPolicy.data();
    if (!this.canPublish(map) || !validPolicy(pin) || !this.validReason(this.publishReason) || this.command().busy()) return;
    dialog.close();
    void this.update(map, 'publish', { expectedVersion: map.revision, expectedPolicy: pin, reason: this.publishReason.trim() });
  }
}
