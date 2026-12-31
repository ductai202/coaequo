
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { FeedbackComponent } from './feedback';
import { LocaleService } from '../core/locale-service';

describe('shared feedback component', () => {
  it('announces the safe error and redraws when switching languages', async () => {
    const fixture = TestBed.createComponent(FeedbackComponent);
    const lang = TestBed.inject(LocaleService);
    lang.set('en');
    fixture.componentRef.setInput('working', true);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role=status]')?.textContent).toContain('Loading');
    fixture.componentRef.setInput('error', { status: 403, key: 'forbidden', correlationId: 'sample-ref-1' });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role=alert]')?.textContent).toContain('Your current account');
    lang.set('vi');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role=alert]')?.textContent).toContain('Tài khoản hiện tại');
    expect(fixture.nativeElement.querySelector('code')?.textContent).toBe('sample-ref-1');
    lang.set('en');
  });
});
