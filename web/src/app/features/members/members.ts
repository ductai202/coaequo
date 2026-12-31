
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, Page, part } from '../../core/api-client';
import { MemberView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-members',
  imports: [FormsModule, BadgeComponent, FeedbackComponent, TableComponent],
  templateUrl: './members.html',
})
export class MembersComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly members = new PagedResource<MemberView>();
  protected readonly command = new Command();
  protected readonly selected = signal<MemberView | null>(null);
  protected readonly roles = signal<ReadonlySet<string>>(new Set());
  protected enabled = true;
  protected reason = '';

  constructor() { this.refresh(); }
  protected refresh(): void { void this.members.refresh(() => this.api.get<Page<MemberView>>('/members')); }
  protected more(): void { void this.members.append(cursor => this.api.get<Page<MemberView>>('/members', { cursor })); }
  protected canChange(member: MemberView): boolean {
    return member.id !== this.session.current()?.actorId
      && allows(member.allowedActions, 'role-changes')
      && !!member.assignableRoles?.length;
  }
  protected select(member: MemberView): void {
    if (!this.canChange(member)) return;
    this.selected.set(member);
    this.roles.set(new Set(member.roles));
    this.enabled = member.enabled;
    this.reason = '';
  }
  protected toggle(role: string, event: Event): void {
    if (!this.selected()?.assignableRoles?.includes(role)) return;
    const updated = new Set(this.roles());
    if ((event.target as HTMLInputElement).checked) updated.add(role); else updated.delete(role);
    this.roles.set(updated);
  }
  protected save(member: MemberView): void {
    if (!this.canChange(member) || !this.reason.trim()) return;
    const body = { roles: [...this.roles()], enabled: this.enabled, expectedVersion: member.version, reason: this.reason.trim() };
    void this.command.run(() => this.api.post<MemberView>(`/members/${part(member.id)}/role-changes`, body), () => {
      this.selected.set(null);
      this.refresh();
    });
  }
}
