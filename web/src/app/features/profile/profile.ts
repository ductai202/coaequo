
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { BusinessPolicyPin, ProfileView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { hasTypedSource, SourceMetadataComponent } from '../../shared/source-metadata';
import { validPolicy, writableProfile } from '../typed-mapping/typed-policy';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-profile',
  imports: [RouterLink, BadgeComponent, FeedbackComponent, TableComponent, SourceMetadataComponent],
  templateUrl: './profile.html',
})
export class ProfileComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly profile = new Resource<ProfileView>();
  protected readonly policy = new Resource<BusinessPolicyPin>();
  private readonly snapshotId = signal('');
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.snapshotId.set(params.get('snapshotId') ?? '');
      this.refresh();
    });
  }
  protected async refresh(): Promise<void> {
    const id = this.snapshotId();
    this.policy.data.set(null); this.policy.error.set(null);
    await this.profile.refresh(() => this.api.get<ProfileView>(`/snapshots/${part(id)}/profile`));
    const current = this.profile.data();
    if (id === this.snapshotId() && current?.snapshot.id === id && this.eligibleTyped(current)) {
      await this.policy.refresh(() => this.api.get<BusinessPolicyPin>('/typed-mappings/policy'));
      const status = this.policy.error()?.status;
      if (id === this.snapshotId() && (status === 401 || status === 403)) this.profile.data.set(null);
    }
  }
  protected eligibleTyped(profile: ProfileView): boolean {
    const actor = this.session.current();
    return writableProfile(profile) && !!actor && !actor.platform && actor.roles.includes('Engineer') && allows(actor.allowedActions, 'mapping-create');
  }
  protected canMapTyped(profile: ProfileView): boolean {
    return this.eligibleTyped(profile) && !this.policy.loading() && !this.policy.error() && validPolicy(this.policy.data());
  }
  protected hasTypedSource = hasTypedSource;
  protected canMap(profile: ProfileView): boolean {
    return !hasTypedSource(profile.snapshot) && profile.complete && profile.snapshot.status === 'Sealed' && allows(this.session.current()?.allowedActions, 'mapping-create');
  }
}
