
import { Route, Routes } from '@angular/router';
import { authGuard } from './core/auth.guard';
import { MessageKey } from './core/locale-service';

type Loader = NonNullable<Route['loadComponent']>;
function tenant(path: string, titleKey: MessageKey, subtitleKey: MessageKey | null, loadComponent: Loader): Route {
  return { path, canActivate: [authGuard], data: { titleKey, subtitleKey, group: 'tenant' }, loadComponent };
}
const invalid = () => import('./features/session/session').then(m => m.InvalidRouteComponent);
const datasets = () => import('./features/datasets/datasets').then(m => m.DatasetsComponent);
const mapping = () => import('./features/mapping/mapping').then(m => m.MappingComponent);
const plans = () => import('./features/plans/plans').then(m => m.PlansComponent);
const approvals = () => import('./features/approvals/approvals').then(m => m.ApprovalsComponent);
const audit = () => import('./features/audit/audit').then(m => m.AuditComponent);

export const routes: Routes = [
  { path: '', redirectTo: 'overview', pathMatch: 'full' },
  { path: 'signin', data: { titleKey: 'signin', subtitleKey: 'signinIntro' },
    loadComponent: () => import('./features/session/session').then(m => m.SigninComponent) },
  { path: 'session-unavailable', data: { titleKey: 'errorHeading' },
    loadComponent: () => import('./features/session/session').then(m => m.SessionUnavailableComponent) },
  { path: 'denied', data: { titleKey: 'notAllowed' }, loadComponent: invalid },
  tenant('overview', 'overview', 'overviewIntro', () => import('./features/overview/overview').then(m => m.OverviewComponent)),
  tenant('connections', 'connections', 'connectionIntro', () => import('./features/connections/connections').then(m => m.ConnectionsComponent)),
  tenant('datasets/:datasetId', 'datasets', 'importIntro', datasets),
  tenant('datasets', 'datasets', 'importIntro', datasets),
  tenant('snapshots/:snapshotId/profile', 'profile', 'profileIntro', () => import('./features/profile/profile').then(m => m.ProfileComponent)),
  tenant('typed-mappings/:mappingId', 'typedMappings', 'typedMappingsIntro', () => import('./features/typed-mapping/typed-mapping').then(m => m.TypedMappingComponent)),
  tenant('typed-mappings', 'typedMappings', 'typedMappingsIntro', () => import('./features/typed-mapping/typed-mapping').then(m => m.TypedMappingComponent)),
  tenant('mappings/:mappingId', 'mapping', 'mappingIntro', mapping),
  tenant('mappings', 'mapping', 'mappingIntro', mapping),
  tenant('conflicts', 'conflicts', 'conflictIntro', () => import('./features/conflicts/conflicts').then(m => m.ConflictsComponent)),
  tenant('cases/:caseId', 'conflictCase', 'conflictCaseIntro', () => import('./features/conflict-detail/conflict-detail').then(m => m.ConflictDetailComponent)),
  tenant('bundle-plans/:bundleId', 'bundlePlans', 'bundlePlansIntro', () => import('./features/bundle-plans/bundle-plans').then(m => m.BundlePlansComponent)),
  tenant('bundle-plans', 'bundlePlans', 'bundlePlansIntro', () => import('./features/bundle-plans/bundle-plans').then(m => m.BundlePlansComponent)),
  tenant('plans/:planId/run', 'run', 'runIntro', () => import('./features/run/run').then(m => m.RunComponent)),
  tenant('plans/:planId/reconciliation', 'reconciliation', 'reconcileIntro', () => import('./features/reconciliation/reconciliation').then(m => m.ReconciliationComponent)),
  tenant('plans/:planId', 'plans', 'planIntro', plans),
  tenant('plans', 'plans', 'planIntro', plans),
  tenant('bundle-approvals/:approvalId', 'bundleApproval', 'bundleApprovalIntro', () => import('./features/bundle-approvals/bundle-approvals').then(m => m.BundleApprovalsComponent)),
  tenant('bundle-approvals', 'bundleApprovals', 'bundleApprovalIntro', () => import('./features/bundle-approvals/bundle-approvals').then(m => m.BundleApprovalsComponent)),
  tenant('approvals/:approvalId', 'approval', 'approvalIntro', approvals),
  tenant('approvals', 'approvals', 'approvalIntro', approvals),
  tenant('trace/:targetConnectionId/:targetId/:fieldId', 'trace', 'auditIntro', audit),
  tenant('audit', 'audit', 'auditIntro', audit),
  tenant('members', 'members', 'membersIntro', () => import('./features/members/members').then(m => m.MembersComponent)),
  { path: 'platform', canActivate: [authGuard], data: { titleKey: 'platform', subtitleKey: 'platformIntro', group: 'platform', platform: true },
    loadComponent: () => import('./features/platform/platform').then(m => m.PlatformComponent) },
  { path: '**', data: { titleKey: 'notFound' }, loadComponent: invalid },
];
