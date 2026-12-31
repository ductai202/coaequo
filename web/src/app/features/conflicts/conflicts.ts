import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page } from '../../core/api-client';
import { ConflictSummary } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { PagedResource } from '../../core/resource';
import { FeedbackComponent } from '../../shared/feedback';
import { entityLabels, reasonLabel, riskLabels, stateLabels } from './conflict-labels';

@Component({
  selector: 'cq-conflicts',
  imports: [RouterLink, FeedbackComponent],
  templateUrl: './conflicts.html',
})
export class ConflictsComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  protected readonly list = new PagedResource<ConflictSummary>();
  protected kind = '';
  protected state = '';
  protected readonly entityLabels = entityLabels;
  protected readonly stateLabels = stateLabels;
  protected readonly riskLabels = riskLabels;
  protected readonly reasonLabel = reasonLabel;

  constructor() { void this.refresh(); }

  protected setKind(kind: string): void { this.kind = kind; void this.refresh(); }
  protected setState(state: string): void { this.state = state; void this.refresh(); }
  private query(cursor?: string): Record<string, string> {
    const params: Record<string, string> = {};
    if (this.kind) params['kind'] = this.kind;
    if (this.state) params['state'] = this.state;
    if (cursor) params['cursor'] = cursor;
    return params;
  }
  protected async refresh(): Promise<void> {
    const query = this.query();
    await this.list.refresh(() => this.api.get<Page<ConflictSummary>>('/conflicts', query));
  }
  protected async more(): Promise<void> {
    await this.list.append(cursor => this.api.get<Page<ConflictSummary>>('/conflicts', this.query(cursor)));
    const status = this.list.error()?.status;
    if (status === 401 || status === 403 || status === 404) this.list.data.set(null);
  }
}
