
import { Component, inject, input } from '@angular/core';
import { Problem } from '../core/api-client';
import { LocaleService, MessageKey } from '../core/locale-service';

@Component({
  selector: 'cq-feedback',
  styles: ':host { display: contents; }',
  template: `
    @if (error(); as problem) {
      <section class="notice error" role="alert">
        <strong>{{ i18n.t(command() ? 'commandError' : 'errorHeading') }}</strong>
        <span>{{ i18n.t(problem.key) }}</span>
        @if (problem.correlationId; as ref) {
          <p class="muted">{{ i18n.t('requestReference') }}: <code>{{ ref }}</code></p>
        }
      </section>
    } @else if (working()) {
      <p class="notice" role="status">{{ i18n.t(command() ? 'working' : 'loading') }}</p>
    } @else if (saved()) {
      <p class="notice" role="status">{{ i18n.t('commandSuccess') }}</p>
    } @else if (empty()) {
      <p class="notice" role="status">{{ i18n.t(emptyMessage()) }}</p>
    }
  `,
})
export class FeedbackComponent {
  protected readonly i18n = inject(LocaleService);
  readonly error = input<Problem | null>(null);
  readonly working = input(false);
  readonly saved = input(false);
  readonly empty = input(false);
  readonly command = input(false);
  readonly emptyMessage = input<MessageKey>('empty');
}

@Component({
  selector: 'cq-table',
  template: `<div class="table-wrap" tabindex="0" role="region" [attr.aria-label]="label()"><ng-content /></div>`,
})
export class TableComponent { readonly label = input.required<string>(); }

@Component({
  selector: 'cq-badge',
  template: `<span class="badge" [class]="tone()">{{ i18n.label(value()) }}</span>`,
})
export class BadgeComponent {
  protected readonly i18n = inject(LocaleService);
  readonly value = input<string | undefined | null>(null);
  protected tone(): string {
    const value = this.value()?.toLowerCase() ?? '';
    if (['sealed','ready','healthy','validated','approved','applied','completed','active','published','accepted','enabled'].includes(value)) return 'ok';
    if (['unknown','paused','working','parked','held','partial','deferred','unresolved'].includes(value)) return 'warn';
    if (['failed','rejected','conflict','expired','stale','suspended'].includes(value)) return 'bad';
    return '';
  }
}
