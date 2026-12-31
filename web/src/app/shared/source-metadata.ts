import { Component, inject, input } from '@angular/core';
import { LocaleService } from '../core/locale-service';

export interface SourceMetadata {
  readonly sourceSystem?: string | null;
  readonly entityKind?: string | null;
}

export function hasTypedSource(value: SourceMetadata | null | undefined): boolean {
  return !!(value?.sourceSystem || value?.entityKind);
}

@Component({
  selector: 'cq-source-metadata',
  template: `
    @if (sourceSystem() || entityKind()) {
      <span class="source-metadata">
        @if (sourceSystem(); as source) { <span>{{ sourceLabel(source) }}</span> }
        @if (entityKind(); as entity) { <span aria-hidden="true"> · </span><span>{{ entityLabel(entity) }}</span> }
        @if (sourceSystem() === 'TargetExport' || sourceSystem() === 'LegacyLms') { <span class="badge">{{ i18n.t('evidenceOnly') }}</span> }
        @if (!sourceSystem() || !entityKind()) { <span>{{ i18n.t('typedDetailsIncomplete') }}</span> }
      </span>
    }
  `,
})
export class SourceMetadataComponent {
  protected readonly i18n = inject(LocaleService);
  readonly sourceSystem = input<string | null | undefined>();
  readonly entityKind = input<string | null | undefined>();

  protected sourceLabel(value: string): string {
    switch (value) {
      case 'LegacyTms': return this.i18n.t('legacyTms');
      case 'LegacyLms': return this.i18n.t('legacyLms');
      case 'TargetExport': return this.i18n.t('targetExport');
      default: return this.i18n.t('unknownSourceType');
    }
  }
  protected entityLabel(value: string): string {
    switch (value) {
      case 'learner': return this.i18n.t('entityLearners');
      case 'course': return this.i18n.t('entityCourses');
      case 'enrollment': return this.i18n.t('entityEnrollments');
      default: return this.i18n.t('unknownRecordType');
    }
  }
}
