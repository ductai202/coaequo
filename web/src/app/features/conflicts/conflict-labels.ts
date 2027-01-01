import { MessageKey } from '../../core/locale-service';
import { ConflictAction } from '../../core/contracts';

export const conflictActions: readonly ConflictAction[] = ['Hold', 'KeepSeparate', 'MergeCandidate', 'SelectVerifiedLink'];
export const actionLabels: Record<ConflictAction, MessageKey> = {
  Hold: 'conflictHold', KeepSeparate: 'conflictKeepSeparate', MergeCandidate: 'conflictRecordMergeCandidate', SelectVerifiedLink: 'conflictSelectLink',
};
export const entityLabels: Record<string, MessageKey> = { learner: 'entityLearners', course: 'entityCourses', enrollment: 'entityEnrollments' };
export const stateLabels: Record<string, MessageKey> = { Open: 'conflictOpen', Held: 'conflictHeld', Resolved: 'conflictResolved' };
export const evidenceLabels: Record<string, MessageKey> = {
  SourceRecord: 'conflictSourceRecord', TargetExportRecord: 'conflictTargetExport', VerifiedLink: 'conflictVerifiedLink',
};
export const riskLabels: Record<string, MessageKey> = { High: 'conflictHigh', Review: 'conflictReview' };
export function reasonLabel(code: string): MessageKey {
  switch (code) {
    case 'similarity_requires_review': return 'conflictSimilarity';
    case 'learner_name_conflict': return 'conflictLearnerName';
    case 'duplicate_content_conflict': return 'conflictDuplicate';
    case 'learner_merge_candidate': return 'conflictMergeCandidate';
    case 'established_link_conflict': case 'multiple_canonical_targets': case 'target_id_identity_conflict': return 'conflictIdentityMismatch';
    case 'unresolved_identity_owner': return 'conflictUnresolvedOwner';
    case 'field_authority_mismatch': case 'field_ownership_undefined': return 'conflictAuthority';
    case 'authority_versions_incomparable_or_not_newer': case 'source_version_unproven': return 'conflictVersions';
    case 'natural_key_change': return 'conflictNaturalKey';
    case 'mandatory_progress_disagrees_or_unproven': return 'conflictProgress';
    case 'unsupported_high_risk_action': case 'login_email_change_held': case 'enrollment_regression_held': case 'deactivation_held': return 'conflictHighRisk';
    case 'invalid_typed_value': case 'required_value_unavailable': case 'invalid_source_identity': return 'conflictInvalidValue';
    default: return 'conflictEvidenceNeedsReview';
  }
}
