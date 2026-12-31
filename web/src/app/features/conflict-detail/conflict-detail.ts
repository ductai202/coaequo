import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { ConflictAction, ConflictDetail, ConflictEvidence } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { FeedbackComponent } from '../../shared/feedback';
import { SourceMetadataComponent } from '../../shared/source-metadata';
import { actionLabels, conflictActions, entityLabels, evidenceLabels, reasonLabel, riskLabels, stateLabels } from '../conflicts/conflict-labels';

@Component({
  selector: 'cq-conflict-detail',
  imports: [RouterLink, FormsModule, FeedbackComponent, SourceMetadataComponent],
  templateUrl: './conflict-detail.html',
})
export class ConflictDetailComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly detail = new Resource<ConflictDetail>();
  protected readonly change = signal(new Command());
  protected readonly id = signal('');
  protected action: ConflictAction | '' = '';
  protected reason = '';
  protected selectedEvidenceId = '';
  protected readonly actionLabels = actionLabels;
  protected readonly entityLabels = entityLabels;
  protected readonly stateLabels = stateLabels;
  protected readonly riskLabels = riskLabels;
  protected readonly evidenceLabels = evidenceLabels;
  protected readonly reasonLabel = reasonLabel;
  private opener: HTMLElement | null = null;

  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.id.set(params.get('caseId') ?? '');
      void this.refresh();
    });
  }
  private resetDraft(): void { this.action = ''; this.reason = ''; this.selectedEvidenceId = ''; }
  protected async refresh(): Promise<void> {
    this.resetDraft();
    this.change.set(new Command());
    const id = this.id();
    if (id) await this.detail.refresh(() => this.api.get<ConflictDetail>(`/cases/${part(id)}`));
  }
  protected choices(item: ConflictDetail): readonly ConflictEvidence[] {
    return Array.isArray(item.evidence) ? item.evidence.filter(ref => ref.kind === 'VerifiedLink' && ref.isSelectable === true && ref.entityKind === item.entityKind && !!ref.id) : [];
  }
  private pinned(item: ConflictDetail): boolean {
    return item.id === this.id() && Number.isSafeInteger(item.caseVersion) && item.caseVersion > 0 &&
      !!item.policyRevisionId && Number.isSafeInteger(item.policyRevision) && item.policyRevision > 0 &&
      /^[a-f0-9]{64}$/i.test(item.policyDigest) && /^[a-f0-9]{64}$/i.test(item.evidenceDigest);
  }
  protected actions(item: ConflictDetail): readonly ConflictAction[] {
    const actor = this.session.current();
    if (!actor || actor.platform || !actor.roles.includes('Steward') || item.isStale !== false ||
        (item.state !== 'Open' && item.state !== 'Held') || !this.pinned(item) || !Array.isArray(item.evidence) || !item.evidence.length)
      return [];
    return conflictActions.filter(action => allows(item.allowedActions, action) &&
      (action !== 'SelectVerifiedLink' || this.choices(item).length > 0));
  }
  protected select(action: ConflictAction): void { this.action = action; this.selectedEvidenceId = ''; }
  protected valid(item: ConflictDetail): boolean {
    return !this.change().busy() && !!this.action && this.actions(item).includes(this.action) &&
      !!this.reason.trim() && this.reason.trim().length <= 256 && !/[\u0000-\u001f\u007f-\u009f]/u.test(this.reason.trim()) &&
      (this.action !== 'SelectVerifiedLink' || this.choices(item).some(ref => ref.id === this.selectedEvidenceId));
  }
  protected review(item: ConflictDetail, dialog: HTMLDialogElement, opener: HTMLElement): void {
    if (!this.valid(item)) return;
    this.opener = opener;
    dialog.showModal();
  }
  protected restoreFocus(): void { this.opener?.focus(); this.opener = null; }
  protected async submit(item: ConflictDetail, dialog: HTMLDialogElement): Promise<void> {
    if (!this.valid(item)) return;
    dialog.close();
    const id = this.id();
    const change = this.change();
    const body = {
      expectedCaseVersion: item.caseVersion, policyRevisionId: item.policyRevisionId, policyRevision: item.policyRevision,
      policyDigest: item.policyDigest, evidenceDigest: item.evidenceDigest,
      action: this.action, reason: this.reason.trim(),
      ...(this.action === 'SelectVerifiedLink' ? { selectedEvidenceId: this.selectedEvidenceId } : {}),
    };
    await change.run(() => this.api.post<ConflictDetail>(`/cases/${part(id)}/decisions`, body), async updated => {
      if (id !== this.id() || change !== this.change()) return;
      this.resetDraft();
      await this.detail.refresh(async () => updated);
    });
    if (id !== this.id() || change !== this.change()) return;
    const status = change.error()?.status;
    // Discard outdated or no-longer-authorized evidence (including the draft). Reload is explicit, never automatic.
    if (status === 401 || status === 403 || status === 404 || status === 409 || status === 412) {
      this.detail.data.set(null);
      this.resetDraft();
    }
  }
}
