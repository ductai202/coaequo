import { MappingField, MappingOp, TypedMappingView } from '../../core/contracts';

const copy = (source: string): MappingOp => ({ op: 'copy', source });
const trim: MappingOp = { op: 'trim' };
const upper: MappingOp = { op: 'normalizeCase', mode: 'upper' };
// Fixed typed mapping contract, not a generic editor. Server supplies the candidate and verifies it independently.
const rules: Record<string, Record<string, readonly MappingOp[]>> = {
  learner: {
    employeeNumber: [copy('emp_no'), trim, upper],
    legalName: [copy('legal_name'), trim],
    status: [copy('st_cd'), trim, { op: 'mapValue', table: { '1': 'Active', '2': 'Inactive', '3': 'On leave' } }],
  },
  course: {
    courseCode: [copy('course_code'), trim, upper], courseRevision: [copy('course_revision'), trim, upper],
    title: [copy('title'), trim],
  },
  enrollment: {
    sessionStartDate: [copy('session_start_date'), { op: 'parseDate', format: 'yyyy-MM-dd' }],
    enrollmentStatus: [copy('enrollment_status'), trim, { op: 'mapValue', table: { Enrolled: 'Enrolled', InProgress: 'InProgress', Completed: 'Completed' } }],
  },
};
function key(value: unknown): string {
  if (Array.isArray(value)) return '[' + value.map(key).join(',') + ']';
  if (value !== null && typeof value === 'object')
    return '{' + Object.entries(value).filter(([, v]) => v != null).sort(([a], [b]) => a.localeCompare(b)).map(([k, v]) => JSON.stringify(k) + ':' + key(v)).join(',') + '}';
  return JSON.stringify(value) ?? '';
}
export function supportedField(map: TypedMappingView, field: MappingField): boolean {
  return Object.hasOwn(rules[map.entityKind] ?? {}, field.targetField);
}
export function canonicalCandidate(map: TypedMappingView, field: MappingField): readonly MappingOp[] | null {
  const rule = rules[map.entityKind]?.[field.targetField];
  const suggestion = field.suggestion;
  if (!rule || !suggestion || suggestion.kind !== 'Exact' || suggestion.sourceField !== rule[0].source ||
      !Array.isArray(suggestion.pipeline) || !map.sourceFields.some(f => f.name === rule[0].source) ||
      key(suggestion.pipeline) !== key(rule)) return null;
  return rule;
}
