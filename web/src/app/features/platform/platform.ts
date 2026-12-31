
import { Component, inject, signal } from '@angular/core';
import { ApiClient, Page, part } from '../../core/api-client';
import { PlatformItem } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

type Section = 'tenants' | 'accounts' | 'jobs' | 'audit';
@Component({
  selector: 'cq-platform',
  imports: [ActionDialogComponent, BadgeComponent, FeedbackComponent, TableComponent],
  templateUrl: './platform.html',
})
export class PlatformComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly session = inject(SessionApi);
  private readonly api = inject(ApiClient);
  protected readonly rows = new PagedResource<PlatformItem>();
  protected readonly command = new Command();
  protected readonly section = signal<Section>('tenants');
  protected readonly sections: readonly Section[] = ['tenants', 'accounts', 'jobs', 'audit'];
  constructor() { this.refresh(); }
  protected changeSection(section: Section): void {
    this.section.set(section);
    this.command.error.set(null);
    this.command.saved.set(false);
    this.refresh();
  }
  protected refresh(): void { void this.rows.refresh(() => this.api.get<Page<PlatformItem>>(`/platform/${this.section()}`)); }
  protected more(): void { void this.rows.append(cursor => this.api.get<Page<PlatformItem>>(`/platform/${this.section()}`, { cursor })); }
  protected allowed(row: PlatformItem, action: 'status' | 'park'): boolean {
    const user = this.session.current();
    const state = row.status ?? row.state;
    if (!user?.platform || !state || !row.version) return false;
    if (action === 'status' && this.section() !== 'accounts' && this.section() !== 'tenants') return false;
    if (action === 'park' && (this.section() !== 'jobs' || state === 'Parked' || state === 'Completed')) return false;
    return allows(row.allowedActions ?? user.allowedActions, action);
  }
  protected statusLabel(row: PlatformItem): MessageKey { return row.status === 'Active' ? 'suspend' : 'activate'; }
  protected status(row: PlatformItem, reason: string): void {
    if (!this.allowed(row, 'status')) return;
    const collection = this.section();
    const status = row.status === 'Active' ? 'Suspended' : 'Active';
    void this.command.run(() => this.api.post<PlatformItem>(`/platform/${collection}/${part(row.id)}/status`, {
      status, expectedVersion: row.version, reason,
    }), () => this.refresh());
  }
  protected park(row: PlatformItem, reason: string): void {
    if (!this.allowed(row, 'park')) return;
    void this.command.run(() => this.api.post<PlatformItem>(`/platform/jobs/${part(row.id)}/park`, { expectedVersion: row.version, reason }),
      () => this.refresh());
  }
}
