import { BusinessPolicyPin, ProfileView } from '../../core/contracts';

export function validPolicy(pin: BusinessPolicyPin | null | undefined): pin is BusinessPolicyPin {
  return !!pin && !!pin.revisionId && Number.isSafeInteger(pin.revision) && pin.revision > 0 && /^[a-f0-9]{64}$/.test(pin.digest);
}
export function samePolicy(a: BusinessPolicyPin | null | undefined, b: BusinessPolicyPin | null | undefined): boolean {
  return validPolicy(a) && validPolicy(b) && a.revisionId === b.revisionId && a.revision === b.revision && a.digest === b.digest;
}
export function writableProfile(profile: ProfileView | null | undefined): boolean {
  const s = profile?.snapshot;
  return !!s && profile?.complete === true && s.status === 'Sealed' && s.accepted > 0 && s.sourceSystem === 'LegacyTms' &&
    !!s.sourceConnectionId && !!s.entityKind && ['learner', 'course', 'enrollment'].includes(s.entityKind) &&
    /^[a-f0-9]{64}$/.test(s.sha256 ?? '');
}
