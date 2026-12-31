
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiClient, Page, part } from '../../core/api-client';
import { AuditView, TraceView } from '../../core/contracts';
import { LocaleService } from '../../core/locale-service';
import { PagedResource, Resource } from '../../core/resource';
import { FeedbackComponent, TableComponent } from '../../shared/feedback';

@Component({
  selector: 'cq-audit',
  imports: [RouterLink, FeedbackComponent, TableComponent],
  templateUrl: './audit.html',
})
export class AuditComponent {
  protected readonly i18n = inject(LocaleService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  protected readonly traceFields = ['employeeNumber','legalName','status','hireDate','sourceVersion'] as const;
  protected readonly audit = new PagedResource<AuditView>();
  protected readonly trace = new Resource<TraceView>();
  protected readonly tracePath = signal<string | null>(null);
  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      const target = params.get('targetConnectionId'), record = params.get('targetId'), field = params.get('fieldId');
      this.tracePath.set(target && record && field ? `/trace/${part(target)}/${part(record)}/${part(field)}` : null);
      this.refresh();
    });
  }
  protected refresh(): void {
    const path = this.tracePath();
    if (path) void this.trace.refresh(() => this.api.get<TraceView>(path));
    else void this.audit.refresh(() => this.api.get<Page<AuditView>>('/audit'));
  }
  protected openField(value: TraceView, field: string): void {
    if (!this.traceFields.some(allowed => allowed === field)) return;
    void this.router.navigate(['/trace', value.targetConnectionId, value.targetId, field]);
  }
  protected more(): void { void this.audit.append(cursor => this.api.get<Page<AuditView>>('/audit', { cursor })); }
}
