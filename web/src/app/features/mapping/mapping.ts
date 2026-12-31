
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { MappingDecision, MappingField, MappingOp, MappingPreview, MappingView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource, Resource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent } from '../../shared/feedback';

type Editor = { decision: MappingDecision; reason: string; source: string; trim: boolean; dateFormat: string; culture: string };
const draft = (): Editor => ({ decision: 'Accept', reason: '', source: '', trim: false, dateFormat: '', culture: '' });
@Component({
  selector: 'cq-mapping',
  imports: [FormsModule, RouterLink, ActionDialogComponent, BadgeComponent, FeedbackComponent],
  templateUrl: './mapping.html',
})
export class MappingComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(SessionApi);
  protected readonly mappings = new PagedResource<MappingView>();
  protected readonly mapping = new Resource<MappingView>();
  protected readonly command = new Command();
  protected readonly preview = new Resource<MappingPreview>();
  protected readonly previewKey = signal('');
  protected readonly selected = signal<string | null>(null);
  protected readonly filter = signal('');
  protected readonly mappingId = signal<string | null>(null);
  protected readonly fields = computed(() => {
    const search = this.filter().trim().toLowerCase();
    return (this.mapping.data()?.fields ?? []).filter(field => !search || field.targetField.toLowerCase().includes(search));
  });
  protected readonly activeField = computed(() => this.mapping.data()?.fields.find(field => field.targetField === this.selected()) ?? null);
  private drafts = new Map<string, Editor>();
  protected editor = draft();
  protected name = '';
  protected snapshotId = '';

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe(params => {
      const id = params.get('snapshotId');
      if (id) this.snapshotId = id;
    });
    this.route.paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      const id = params.get('mappingId');
      if (this.mappingId() !== id) {
        this.drafts.clear();
        this.selected.set(null);
        this.editor = draft();
        this.filter.set('');
      }
      this.mappingId.set(id);
      this.refresh();
    });
  }
  protected canCreate(): boolean { return allows(this.session.current()?.allowedActions, 'mapping-create'); }
  protected canEdit(map: MappingView): boolean { return allows(map.allowedActions, 'decisions') && map.status !== 'Published'; }
  protected canPublish(map: MappingView): boolean { return allows(map.allowedActions, 'publish') && map.status !== 'Published'; }
  protected refresh(): void {
    const id = this.mappingId();
    if (id) {
      void this.mapping.refresh(() => this.api.get<MappingView>(`/mappings/${part(id)}`));
    } else {
      void this.mappings.refresh(() => this.api.sourcePage<MappingView>('/mappings'));
    }
  }
  protected more(): void { void this.mappings.append(cursor => this.api.sourcePage<MappingView>('/mappings', cursor)); }
  protected create(): void {
    if (!this.canCreate() || !this.snapshotId.trim() || !this.name.trim()) return;
    const body = { snapshotId: this.snapshotId.trim(), name: this.name.trim() };
    void this.command.run(() => this.api.post<MappingView>('/mappings', body), async map => { await this.router.navigate(['/mappings', map.id]); });
  }
  protected select(field: MappingField): void {
    const old = this.selected();
    if (old) this.drafts.set(old, this.editor);
    this.selected.set(field.targetField);
    const copy = field.pipeline?.find(op => op.op === 'copy');
    const date = field.pipeline?.find(op => op.op === 'parseDate');
    const number = field.pipeline?.find(op => op.op === 'parseNumber');
    this.editor = this.drafts.get(field.targetField) ?? {
      ...draft(), decision: field.decision ?? (field.suggestion?.pipeline?.length ? 'Accept' : 'Defer'),
      reason: field.reason ?? '', source: copy?.source ?? field.suggestion?.sourceField ?? '',
      trim: field.pipeline?.some(op => op.op === 'trim') ?? false, dateFormat: date?.format ?? '', culture: number?.culture ?? '',
    };
  }
  protected evidence(field: MappingField): readonly string[] {
    const evidence = field.suggestion?.evidence;
    return typeof evidence === 'string' ? [evidence] : evidence ?? [];
  }
  protected previewField(map: MappingView, field: MappingField): void {
    this.previewKey.set(this.key(map, field));
    const path = '/mappings/' + part(map.id) + '/versions/' + part(String(map.revision)) + '/fields/' + part(field.targetField) + '/preview';
    void this.preview.refresh(() => this.api.get<MappingPreview>(path));
  }
  protected key(map: MappingView, field: MappingField): string { return [map.id, map.revision, field.targetField].join(':'); }
  protected editorKind(field: MappingField): string {
    const type = field.dataType.toLowerCase();
    if (type.includes('date')) return 'date';
    if (type === 'int' || type === 'integer' || type === 'int32') return 'number';
    if (type === 'status' || field.targetField.toLowerCase() === 'status') return 'status';
    return 'text';
  }
  protected valid(field: MappingField): boolean {
    if (!this.editor.reason.trim()) return false;
    if (this.editor.decision === 'Accept') return !!field.suggestion?.pipeline?.length;
    if (this.editor.decision !== 'Change') return true;
    return !!this.editor.source && (this.editorKind(field) !== 'date' || !!this.editor.dateFormat);
  }
  protected save(map: MappingView, field: MappingField): void {
    if (!this.canEdit(map) || !this.valid(field)) return;
    const pipeline: MappingOp[] = [];
    if (this.editor.decision === 'Change') {
      pipeline.push({ op: 'copy', source: this.editor.source });
      if (this.editor.trim) pipeline.push({ op: 'trim' });
      switch (this.editorKind(field)) {
        case 'date': pipeline.push({ op: 'parseDate', format: this.editor.dateFormat }); break;
        case 'number': pipeline.push({ op: 'parseNumber', culture: this.editor.culture, mode: 'integer' }); break;
        case 'status': pipeline.push({ op: 'mapValue', table: { '1': 'Active', '2': 'Inactive', '3': 'On leave' } }); break;
      }
    }
    const body = {
      targetField: field.targetField, decision: this.editor.decision,
      expectedVersion: map.revision, reason: this.editor.reason.trim(), ...(pipeline.length ? { pipeline } : {}),
    };
    void this.command.run(() => this.api.post<MappingView>(`/mappings/${part(map.id)}/decisions`, body), () => this.refresh());
  }
  protected publish(map: MappingView, reason: string): void {
    if (!this.canPublish(map)) return;
    void this.command.run(() => this.api.post<MappingView>(`/mappings/${part(map.id)}/publish`, { expectedVersion: map.revision, reason }), () => this.refresh());
  }
}
