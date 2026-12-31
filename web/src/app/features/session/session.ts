
import { Component, computed, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { LocaleService } from '../../core/locale-service';
import { SessionApi } from '../../core/session-api';
import { localReturnUrl } from '../../core/permissions';

@Component({
  selector: 'cq-signin',
  template: `
    <section class="panel stack">
      <p>{{ i18n.t('signinFooter') }}</p>
      @if (failed()) { <p class="notice warn" role="alert">{{ i18n.t('sessionRequired') }}</p> }
      <div class="actions">
        <a class="button primary" [href]="signin()">{{ i18n.t('signinAction') }}</a>
        <a class="button" href="/api/v1/session/signin?scope=platform&amp;returnUrl=%2Fplatform">{{ i18n.t('platform') }}</a>
      </div>
    </section>
  `,
})
export class SigninComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly session = inject(SessionApi);
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap);
  protected readonly failed = computed(() => this.query()?.get('error') === 'identity_unavailable');
  protected readonly signin = computed(() => this.session.signinUrl(this.query()?.get('returnUrl') ?? null));
}
@Component({
  selector: 'cq-session-unavailable',
  imports: [RouterLink],
  template: `
    <section class="panel stack">
      <p role="alert">{{ i18n.t('serverUnavailable') }}</p>
      <div class="actions"><a class="button" [routerLink]="back">{{ i18n.t('refresh') }}</a></div>
    </section>
  `,
})
export class SessionUnavailableComponent {
  protected readonly i18n = inject(LocaleService);
  protected readonly back = localReturnUrl(inject(ActivatedRoute).snapshot.queryParamMap.get('returnUrl'));
}
@Component({
  selector: 'cq-invalid-route',
  imports: [RouterLink],
  template: `<div class="panel stack"><p>{{ i18n.t('notAllowedHelp') }}</p><div class="actions"><a class="button" [routerLink]="home">{{ i18n.t('localBack') }}</a></div></div>`,
})
export class InvalidRouteComponent {
  protected readonly i18n = inject(LocaleService);
  protected readonly home = inject(SessionApi).current()?.platform ? '/platform' : '/overview';
}
