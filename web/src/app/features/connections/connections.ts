
import { Component, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient } from '../../core/api-client';
import { ConnectionView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-connections',
  imports: [FormsModule, BadgeComponent, FeedbackComponent, TableComponent],
  template: `
    <div class="stage">
      <section class="panel stack">
        <div class="split"><h2>{{ i18n.t('connections') }}</h2><button type="button" (click)="refresh()">{{ i18n.t('refresh') }}</button></div>
        <cq-feedback [working]="connections.loading()" [error]="connections.error()" [empty]="connections.data()?.items?.length === 0" emptyMessage="noConnections" />
        @if (connections.data(); as result) {
          @if (result.items.length) {
            <cq-table [label]="i18n.t('connections')"><table>
              <thead><tr><th scope="col">{{ i18n.t('name') }}</th><th scope="col">{{ i18n.t('adapter') }}</th><th scope="col">{{ i18n.t('status') }}</th></tr></thead>
              <tbody>
                @for (connection of result.items; track connection.id) {
                  <tr><td><strong>{{ connection.name }}</strong><br><code>{{ connection.id }}</code></td>
                    <td>{{ i18n.label(connection.kind) }} @if (connection.targetNamespace) { <br><code>{{ connection.targetNamespace }}</code> }</td>
                    <td><cq-badge [value]="connection.status" /></td></tr>
                }
              </tbody>
            </table></cq-table>
          }
          @if (result.nextCursor) { <div class="actions"><button type="button" [disabled]="connections.loading()" (click)="more()">{{ i18n.t('loadMore') }}</button></div> }
        }
      </section>
      @if (canCreate()) {
        <section class="panel stack" aria-labelledby="register-connection">
          <h2 id="register-connection">{{ i18n.t('addConnection') }}</h2>
          <form class="stack" (ngSubmit)="register()">
            <div class="form-grid">
              <label class="form-field">{{ i18n.t('name') }}<input name="name" [(ngModel)]="name" required maxlength="120"></label>
              <label class="form-field">{{ i18n.t('adapter') }}
                <select name="kind" [(ngModel)]="kind"><option value="CsvSource">{{ i18n.t('adapterCsv') }}</option><option value="LearnerSimulator">{{ i18n.t('adapterSimulator') }}</option></select>
              </label>
              @if (kind === 'LearnerSimulator') {
                <label class="form-field">{{ i18n.t('destination') }}
                  <select name="targetNamespace" [(ngModel)]="targetNamespace">
                    <option value="primary">primary</option><option value="secondary">secondary</option><option value="nonidempotent">nonidempotent</option>
                  </select>
                </label>
              }
            </div>
            <cq-feedback [command]="true" [working]="create.busy()" [error]="create.error()" [saved]="create.saved()" />
            <div class="actions"><button type="submit" class="primary" [disabled]="!name.trim() || create.busy()">{{ i18n.t('addConnection') }}</button></div>
          </form>
        </section>
      } @else { <p class="notice">{{ i18n.t('requiresPermission') }}</p> }
    </div>
  `,
})
export class ConnectionsComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  protected readonly connections = new PagedResource<ConnectionView>();
  protected readonly create = new Command();
  protected name = '';
  protected kind = 'CsvSource';
  protected targetNamespace = 'primary';
  constructor() { this.refresh(); }
  protected canCreate(): boolean { return allows(this.session.current()?.allowedActions, 'connection-create'); }
  protected refresh(): void { void this.connections.refresh(() => this.api.sourcePage<ConnectionView>('/connections')); }
  protected more(): void { void this.connections.append(cursor => this.api.sourcePage<ConnectionView>('/connections', cursor)); }
  protected register(): void {
    if (!this.canCreate() || !this.name.trim()) return;
    const body = { name: this.name.trim(), kind: this.kind, ...(this.kind === 'LearnerSimulator' ? { targetNamespace: this.targetNamespace } : {}) };
    void this.create.run(() => this.api.post<ConnectionView>('/connections', body), () => { this.name = ''; this.refresh(); });
  }
}
