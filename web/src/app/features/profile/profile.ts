
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { ProfileView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-profile',
  imports: [RouterLink, BadgeComponent, FeedbackComponent, TableComponent],
  templateUrl: './profile.html',
})
export class ProfileComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly profile = new Resource<ProfileView>();
  private readonly snapshotId = signal('');
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.snapshotId.set(params.get('snapshotId') ?? '');
      this.refresh();
    });
  }
  protected refresh(): void { void this.profile.refresh(() => this.api.get<ProfileView>(`/snapshots/${part(this.snapshotId())}/profile`)); }
  protected canMap(profile: ProfileView): boolean {
    return profile.complete && profile.snapshot.status === 'Sealed' && allows(this.session.current()?.allowedActions, 'mapping-create');
  }
}
