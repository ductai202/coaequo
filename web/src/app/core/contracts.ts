
import { ActionResource } from './api-client';

export interface ConnectionView extends ActionResource {
  id: string; name: string; kind: string; status: string; version: number; targetNamespace?: string | null;
}
export interface SnapshotView extends ActionResource {
  id: string; datasetId: string; status: string; revision: number; sha256?: string | null;
  read: number; accepted: number; rejected: number; problemCode?: string; createdAt: string;
}
export interface DatasetView {
  id: string; name: string; sourceConnectionId: string; latestSnapshot?: SnapshotView | null;
}
export interface ProfileField {
  name: string; ordinal: number; dataType: string;
  presence: { missing: number; null: number; empty: number; placeholder: number; value: number };
  distinctCount: number; candidateKey: boolean; classifiedPersonal: boolean;
}
export interface ProfileView {
  snapshot: SnapshotView; fields: readonly ProfileField[]; rejections: readonly { code: string; count: number }[]; complete: boolean;
}
export interface MappingOp {
  op: string; source?: string; sources?: readonly string[]; value?: string; format?: string;
  culture?: string; table?: Readonly<Record<string, string>>; separator?: string; index?: number; entity?: string; mode?: string;
}
export type MappingDecision = 'Accept' | 'Change' | 'Reject' | 'Defer';
export interface MappingField {
  targetField: string; dataType: string; required: boolean;
  suggestion?: { sourceField?: string; kind: string; evidence: string | readonly string[]; pipeline: readonly MappingOp[] } | null;
  decision?: MappingDecision; pipeline?: readonly MappingOp[]; reason?: string; status: string;
}
export interface MappingPreview {
  targetField: string; sampleCount: number; ready: number; held: number;
  problemCounts: readonly { code: string; count: number }[]; coverage: 'BoundedSample';
}
export interface MappingView extends ActionResource {
  id: string; name: string; snapshotId: string; snapshotHash: string; revision: number; publishedVersion?: number | null;
  status: string; hash?: string | null; policyVersion: string | number;
  sourceFields: readonly { name: string; kind: string; ordinal: number }[]; fields: readonly MappingField[];
}
export interface PlanView extends ActionResource {
  id: string; snapshotId: string; mappingId: string; mappingVersion: number; targetConnectionId: string;
  parentPlanId?: string | null; createdBy?: string; state: string; version: number; contentHash?: string | null;
  total: number; eligible: number; held: number; unchanged: number; duplicate: number; rejected: number;
  policyVersion?: string | number; approvalId?: string | null; createdAt?: string;
  checks?: readonly { code: string; passed: boolean }[];
  heldReasons?: readonly { code: string; count: number }[];
}
export interface ApprovalView extends ActionResource {
  id: string; planId: string; state: string; version: number; contentHash: string;
  requesterId: string; requesterName?: string | null; reviewerId?: string | null; reason?: string;
  expiresAt?: string | null; snapshotId?: string | null; mappingVersion?: number; held?: number;
  decision?: string | null; decisionReason?: string | null; policyVersion?: string | number; targetConnectionId?: string;
  total?: number; eligible?: number;
  supersedesApprovalId?: string | null; remainingPending?: number | null; alreadyApplied?: number | null;
}
export interface MemberView extends ActionResource {
  id: string; displayName: string; roles: readonly string[]; enabled: boolean; version: number;
  assignableRoles?: readonly string[];
}
export interface AuditView {
  id: string; action: string; actorId?: string | null; subjectId?: string | null;
  happenedAt: string; correlationId?: string | null; reason?: string | null;
}
export interface OverviewView { name: string; members: number; auditEvents: number; }
export interface RunItem extends ActionResource {
  id: string; sourceRow: number; state: string; reason?: string; targetId?: string | null; targetVersion?: number | null;
}
export interface RunView extends ActionResource {
  plan: PlanView;
  counts: { pending: number; sending: number; applied: number; unknown: number; rejected: number; held: number; duplicate: number; unchanged: number };
  items: readonly RunItem[];
  nextCursor?: number | string | null;
}
export interface MismatchView extends ActionResource {
  itemId?: string; sourceRow: number; state: string; reason?: string;
  targetConnectionId?: string; targetId?: string; fieldId?: string;
}
export interface ReconciliationView extends ActionResource {
  planId: string; version?: number; state: string; matched: number; missing: number; changed: number;
  duplicates: number; unknown: number; held: number; total: number; items: readonly MismatchView[];
  nextCursor?: number | string | null;
}
export interface TraceView {
  targetConnectionId: string; targetId: string; fieldId: string; planId: string; snapshotId: string;
  mappingId: string; mappingVersion: number; sourceRow: number; sourceHash?: string; approvalId?: string;
  attemptState?: string; expectedHash?: string;
}
export interface PlatformItem extends ActionResource {
  id: string; name?: string; displayName?: string; tenantId?: string; state?: string; status?: string;
  kind?: string; version: number; createdAt?: string; updatedAt?: string; reason?: string; correlationId?: string;
  action?: string; happenedAt?: string; actorId?: string; subjectId?: string;
}
