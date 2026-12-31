
import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, part } from '../../core/api-client';
import { ConnectionView, DatasetView, SnapshotView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { allows } from '../../core/permissions';
import { Command, PagedResource } from '../../core/resource';
import { SessionApi } from '../../core/session-api';
import { SourceMetadataComponent } from '../../shared/source-metadata';
import { ActionDialogComponent } from '../../shared/action-dialog';
import { BadgeComponent, FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-datasets',
  imports: [RouterLink, FormsModule, ActionDialogComponent, BadgeComponent, FeedbackComponent, TableComponent, SourceMetadataComponent],
  templateUrl: './datasets.html',
})
export class DatasetsComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly session = inject(SessionApi);
  private readonly router = inject(Router);
  protected readonly datasets = new PagedResource<DatasetView>();
  protected readonly snapshots = new PagedResource<SnapshotView>();
  protected readonly connections = new PagedResource<ConnectionView>();
  protected readonly upload = new Command();
  protected readonly resume = new Command();
  protected readonly datasetId = signal<string | null>(null);
  protected readonly file = signal<File | null>(null);
  private readonly fileInput = viewChild<ElementRef<HTMLInputElement>>('fileInput');
  protected datasetName = '';
  protected sourceConnectionId = '';
  protected encoding = 'utf-8';
  protected delimiter = ',';
  protected duplicatePolicy = '';
  protected hasHeader = false;

  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      this.datasetId.set(params.get('datasetId'));
      this.refresh();
    });
  }
  protected selectedConnection(): ConnectionView | undefined { return this.connections.data()?.items.find(connection => connection.id === this.sourceConnectionId); }
  protected canImport(): boolean { return allows(this.session.current()?.allowedActions, 'dataset-import'); }
  protected canResume(snapshot: SnapshotView): boolean { return allows(snapshot.allowedActions, 'resume'); }
  protected refresh(): void {
    void this.datasets.refresh(() => this.api.sourcePage<DatasetView>('/datasets'));
    if (this.canImport()) void this.connections.refresh(() => this.api.sourcePage<ConnectionView>('/connections'));
    this.refreshSnapshots();
  }
  protected refreshSnapshots(): void {
    const dataset = this.datasetId();
    if (dataset) void this.snapshots.refresh(() => this.api.sourcePage<SnapshotView>(`/datasets/${part(dataset)}/snapshots`));
  }
  protected moreConnections(): void { void this.connections.append(after => this.api.sourcePage<ConnectionView>('/connections', after)); }
  protected moreDatasets(): void { void this.datasets.append(cursor => this.api.sourcePage<DatasetView>('/datasets', cursor)); }
  protected moreSnapshots(): void {
    const id = this.datasetId();
    if (id) void this.snapshots.append(cursor => this.api.sourcePage<SnapshotView>(`/datasets/${part(id)}/snapshots`, cursor));
  }
  protected selectFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.item(0) ?? null);
  }
  protected toggleDuplicate(event: Event): void {
    this.duplicatePolicy = (event.target as HTMLInputElement).checked ? 'new-snapshot' : '';
  }
  protected validFile(): boolean {
    const file = this.file();
    return !!file && file.size > 0 && file.name.toLowerCase().endsWith('.csv');
  }
  protected startImport(): void {
    const file = this.file();
    if (!this.canImport() || !file || !this.validFile() || !this.datasetName.trim() || !this.sourceConnectionId || !this.hasHeader) return;
    const form = new FormData();
    form.set('file', file);
    form.set('datasetName', this.datasetName.trim());
    form.set('sourceConnectionId', this.sourceConnectionId);
    form.set('encoding', this.encoding);
    form.set('delimiter', this.delimiter);
    form.set('hasHeader', String(this.hasHeader));
    if (this.duplicatePolicy) form.set('duplicatePolicy', this.duplicatePolicy);
    void this.upload.run(() => this.api.post<SnapshotView>('/datasets/imports', form), async snapshot => {
      this.file.set(null);
      const input = this.fileInput()?.nativeElement;
      if (input) input.value = '';
      this.duplicatePolicy = '';
      this.hasHeader = false;
      this.datasetName = '';
      await this.router.navigate(['/datasets', snapshot.datasetId]);
      this.refresh();
    });
  }
  protected resumeImport(snapshot: SnapshotView, reason: string): void {
    if (!this.canResume(snapshot)) return;
    void this.resume.run(() => this.api.post<SnapshotView>(`/snapshots/${part(snapshot.id)}/resume`, { expectedVersion: snapshot.revision, reason }), () => this.refreshSnapshots());
  }
}
