
import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { OverviewView } from '../../core/contracts';
import { LocaleService, MessageKey } from '../../core/locale-service';
import { Resource } from '../../core/resource';
import { FeedbackComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-overview',
  imports: [RouterLink, FeedbackComponent],
  template: `
    <div class="stage">
      <cq-feedback [working]="summary.loading()" [error]="summary.error()" />
      @if (summary.error()) { <div class="actions"><button type="button" (click)="refresh()">{{ i18n.t('refresh') }}</button></div> }
      @if (summary.data(); as data) {
        <section class="panel stack" aria-labelledby="workspace-figures">
          <h2 id="workspace-figures">{{ i18n.t('workspace') }}</h2>
          <dl class="fact-grid">
            @for (stat of stats; track stat.label) {
              <div><dt>{{ i18n.t(stat.label) }}</dt><dd class="metric">{{ i18n.number(data[stat.key]) }}</dd></div>
            }
          </dl>
        </section>
      }
      <section class="panel stack" aria-labelledby="next-steps">
        <h2 id="next-steps">{{ i18n.t('nextSteps') }}</h2>
        <ol class="process">
          @for (step of steps; track step.route; let index = $index) {
            <li><span class="step-index" aria-hidden="true">{{ index + 1 }}</span>
              <div><a [routerLink]="step.route">{{ i18n.t(step.name) }}</a><p class="muted">{{ i18n.t(step.note) }}</p></div>
            </li>
          }
        </ol>
      </section>
    </div>
  `,
})
export class OverviewComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  protected readonly summary = new Resource<OverviewView>();
  protected readonly stats: readonly { label: MessageKey; key: 'members' | 'auditEvents' }[] = [
    { label: 'members', key: 'members' },
    { label: 'events', key: 'auditEvents' },
  ];
  protected readonly steps: readonly { name: MessageKey; note: MessageKey; route: string }[] = [
    { name: 'connections', note: 'setupStep', route: '/connections' },
    { name: 'datasets', note: 'importStep', route: '/datasets' },
    { name: 'mapping', note: 'mappingStep', route: '/mappings' },
    { name: 'plans', note: 'reviewStep', route: '/plans' },
    { name: 'approvals', note: 'runStep', route: '/approvals' },
  ];
  constructor() { this.refresh(); }
  protected refresh(): void { void this.summary.refresh(() => this.api.get<OverviewView>('/workspace/overview')); }
}
