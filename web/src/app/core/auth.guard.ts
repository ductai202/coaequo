
import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { localReturnUrl } from './permissions';
import { SessionApi } from './session-api';

export const authGuard: CanActivateFn = async (route, target) => {
  const session = inject(SessionApi);
  const router = inject(Router);
  const result = await session.refresh();
  const returnUrl = localReturnUrl(target.url);
  if (result.kind === 'error') return router.createUrlTree(['/session-unavailable'], { queryParams: { returnUrl } });
  if (result.kind !== 'ready') return router.createUrlTree(['/signin'], { queryParams: { returnUrl } });
  const platformRoute = route.data['platform'] === true;
  if (platformRoute !== result.session.platform) {
    if (target.url === '/overview' && result.session.platform) return router.parseUrl('/platform');
    return router.parseUrl('/denied');
  }
  return true;
};
