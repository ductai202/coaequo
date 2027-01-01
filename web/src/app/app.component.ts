
import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, inject, Injector, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { LocaleService, MessageKey } from './core/locale-service';
import { Command } from './core/resource';
import { SessionApi } from './core/session-api';
import { FeedbackComponent } from './shared/feedback';

type NavLink = { label: MessageKey; route: string };
type NavGroup = { title: MessageKey; links: NavLink[] };
const tenantNav: NavGroup[] = [
  { title: 'prepare', links: [
    { label: 'overview', route: '/overview' }, { label: 'connections', route: '/connections' },
    { label: 'datasets', route: '/datasets' }, { label: 'mapping', route: '/mappings' }, { label: 'typedMappings', route: '/typed-mappings' },
  ] },
  { title: 'review', links: [{ label: 'plans', route: '/plans' }, { label: 'bundlePlans', route: '/bundle-plans' }, { label: 'approvals', route: '/approvals' }, { label: 'bundleApprovals', route: '/bundle-approvals' }, { label: 'conflicts', route: '/conflicts' }] },
  { title: 'operate', links: [{ label: 'audit', route: '/audit' }] },
  { title: 'administer', links: [{ label: 'members', route: '/members' }] },
];
const platformNav: NavGroup[] = [{ title: 'administer', links: [{ label: 'platform', route: '/platform' }] }];

@Component({
  selector: 'cq-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet, FeedbackComponent],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css',
})
export class AppComponent {
  protected readonly i18n = inject(LocaleService);
  protected readonly session = inject(SessionApi);
  protected readonly logoutCommand = new Command();
  private readonly router = inject(Router);
  private readonly doc = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  protected readonly menuOpen = signal(false);
  protected readonly routeGroup = signal<'tenant' | 'platform' | 'public'>('public');
  protected readonly title = signal<MessageKey>('signin');
  protected readonly subtitle = signal<MessageKey | null>(null);
  protected readonly groups = computed(() => this.session.current()?.platform ? platformNav : tenantNav);
  protected readonly home = computed(() => this.session.current()?.platform ? '/platform' : '/overview');

  constructor() {
    this.router.events.pipe(filter((event) => event instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => {
      let route = this.router.routerState.snapshot.root;
      while (route.firstChild) route = route.firstChild;
      this.routeGroup.set((route.data['group'] as 'tenant' | 'platform' | 'public' | undefined) ?? 'public');
      this.title.set((route.data['titleKey'] as MessageKey | undefined) ?? 'notFound');
      this.subtitle.set((route.data['subtitleKey'] as MessageKey | undefined) ?? null);
      this.menuOpen.set(false);
      this.updateTitle();
      afterNextRender(() => this.doc.getElementById('cq-title')?.focus({ preventScroll: true }), { injector: this.injector });
    });
  }
  protected skip(event: Event): void {
    const main = this.doc.getElementById('content');
    if (!main) return;
    event.preventDefault();
    main.focus();
    main.scrollIntoView({ block: 'start' });
  }
  protected setLanguage(lang: 'en' | 'vi'): void {
    this.i18n.set(lang);
    this.updateTitle();
  }
  protected logout(): void {
    void this.logoutCommand.run(() => this.session.logout(), async () => { await this.router.navigateByUrl('/signin'); });
  }
  private updateTitle(): void { this.doc.title = `${this.i18n.t(this.title())} | Coaequo`; }
}
