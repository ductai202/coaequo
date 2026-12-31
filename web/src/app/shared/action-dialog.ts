
import { Component, ElementRef, inject, input, output, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { LocaleService, MessageKey } from '../core/locale-service';

let nextDialogId = 0;
@Component({
  selector: 'cq-action-dialog',
  imports: [FormsModule],
  template: `
    <button type="button" [class]="intent()" [disabled]="busy()" (click)="open()">{{ i18n.t(label()) }}</button>
    <dialog #dialog [attr.aria-labelledby]="id + '-title'" [attr.aria-describedby]="id + '-help'" (close)="restoreFocus()">
      <h2 [id]="id + '-title'">{{ i18n.t(label()) }}</h2>
      <p class="notice warn" [id]="id + '-help'">{{ i18n.t(help()) }}</p>
      <form class="stack" (ngSubmit)="confirm()">
        <label class="form-field" [for]="id + '-reason'">{{ i18n.t('reason') }}
          <textarea [id]="id + '-reason'" name="reason" [(ngModel)]="reason" required maxlength="500"></textarea>
        </label>
        <div class="actions">
          <button type="button" (click)="dialog.close()">{{ i18n.t('cancel') }}</button>
          <button type="submit" class="primary" [disabled]="!reason.trim() || busy()">{{ i18n.t('confirm') }}</button>
        </div>
      </form>
    </dialog>
  `,
})
export class ActionDialogComponent {
  protected readonly i18n = inject(LocaleService);
  readonly label = input.required<MessageKey>();
  readonly help = input<MessageKey>('safeReview');
  readonly intent = input<'primary' | 'danger' | ''>('');
  readonly busy = input(false);
  readonly accepted = output<string>();
  protected readonly id = `cq-action-${++nextDialogId}`;
  protected reason = '';
  private readonly element = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private opener: HTMLElement | null = null;

  protected open(): void {
    const dialog = this.element().nativeElement;
    this.opener = dialog.ownerDocument.activeElement instanceof HTMLElement ? dialog.ownerDocument.activeElement : null;
    this.reason = '';
    dialog.showModal();
  }
  protected confirm(): void {
    if (!this.reason.trim() || this.busy()) return;
    this.element().nativeElement.close();
    this.accepted.emit(this.reason.trim());
  }
  protected restoreFocus(): void {
    this.opener?.focus();
    this.opener = null;
  }
}
