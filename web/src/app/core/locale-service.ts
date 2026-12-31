
import { DOCUMENT } from '@angular/common';
import { inject, Injectable, signal } from '@angular/core';
import en from '../../assets/i18n/en.json';
import vi from '../../assets/i18n/vi.json';

export type Locale = 'en' | 'vi';
export type MessageKey = keyof typeof en;
const dictionaries: Record<Locale, Record<MessageKey, string>> = { en, vi };
const key = 'coaequo.locale';
const stateLabels: Record<string, [string, string]> = {
  active: ['Active', 'Đang hoạt động'], enabled: ['Enabled', 'Đã bật'],
  suspended: ['Suspended', 'Tạm khóa'], disabled: ['Disabled', 'Đã tắt'],
  ready: ['Ready', 'Sẵn sàng'], healthy: ['Healthy', 'Bình thường'],
  receiving: ['Receiving file', 'Đang nhận tệp'], importing: ['Importing', 'Đang nhập'],
  profiling: ['Profiling', 'Đang phân tích'], sealed: ['Sealed', 'Đã niêm phong'],
  failed: ['Failed', 'Thất bại'], cancelled: ['Cancelled', 'Đã hủy'],
  draft: ['Draft', 'Bản nháp'], published: ['Published', 'Đã công bố'],
  validated: ['Validated', 'Đã kiểm tra'], awaitingapproval: ['Awaiting approval', 'Chờ duyệt'],
  validating: ['Validating', 'Đang kiểm tra'], needsreconciliation: ['Needs reconciliation', 'Cần đối soát'],
  checked: ['Checked', 'Đã kiểm tra'], required: ['Required', 'Bắt buộc'],
  omitted: ['Omitted', 'Đã bỏ qua'], review: ['Review needed', 'Cần xem xét'],
  notrun: ['Not run', 'Chưa chạy'], incomplete: ['Incomplete', 'Chưa hoàn tất'],
  pending: ['Pending', 'Đang chờ'], approved: ['Approved', 'Đã duyệt'],
  rejected: ['Rejected', 'Bị từ chối'], expired: ['Expired', 'Đã hết hạn'],
  scheduled: ['Scheduled', 'Đã lên lịch'], running: ['Running', 'Đang chạy'],
  sending: ['Sending', 'Đang gửi'], retrywait: ['Waiting for safe retry', 'Chờ thử lại an toàn'],
  paused: ['Paused', 'Đã tạm dừng'], parked: ['Parked', 'Đã giữ việc mới'],
  held: ['Held', 'Đang giữ'], applied: ['Applied', 'Đã áp dụng'],
  completed: ['Completed', 'Đã hoàn thành'], partial: ['Incomplete', 'Chưa hoàn tất'],
  unknown: ['Unknown', 'Chưa rõ'], conflict: ['Conflict', 'Xung đột'],
  unchanged: ['Unchanged', 'Không thay đổi'], create: ['Create', 'Tạo mới'], update: ['Update', 'Cập nhật'],
  accepted: ['Accepted', 'Đã chấp nhận'], changed: ['Changed', 'Đã thay đổi'],
  deferred: ['Deferred', 'Đã hoãn'], unresolved: ['Unresolved', 'Chưa xử lý'],
  missing: ['Missing', 'Thiếu'], duplicate: ['Duplicate', 'Trùng lặp'],
  stale: ['Stale', 'Đã cũ'], unauthorized: ['Unauthorized', 'Không có quyền'],
  steward: ['Data steward', 'Người quản trị dữ liệu'],
  operator: ['Operator', 'Vận hành'], engineer: ['Engineer', 'Kỹ sư'],
  approver: ['Approver', 'Người duyệt'], auditor: ['Auditor', 'Kiểm toán'],
  tenantadmin: ['Tenant administrator', 'Quản trị đơn vị'], platformadmin: ['Platform administrator', 'Quản trị nền tảng'],
  csvsource: ['CSV upload', 'Tải lên CSV'], learnersimulator: ['Synthetic target simulator', 'Trình mô phỏng đích mẫu'],
  exact: ['Exact name', 'Trùng tên'], alias: ['Known alias', 'Bí danh đã biết'],
  lookupinconclusive: ['Destination result inconclusive', 'Chưa đủ bằng chứng ở đích'],
  none: ['No suggestion', 'Không có gợi ý'], text: ['Text', 'Văn bản'],
  date: ['Date', 'Ngày'], boolean: ['Yes/no', 'Có/không'],
};
@Injectable({ providedIn: 'root' })
export class LocaleService {
  private readonly doc = inject(DOCUMENT);
  private readonly value = signal<Locale>(this.readPreference());
  readonly language = this.value.asReadonly();
  constructor() { this.doc.documentElement.lang = this.language(); }
  set(lang: Locale): void {
    this.value.set(lang);
    this.doc.documentElement.lang = lang;
    try { this.doc.defaultView?.localStorage.setItem(key, lang); } catch { /* Browser declined storage. */ }
  }
  private readPreference(): Locale {
    try { return this.doc.defaultView?.localStorage.getItem(key) === 'vi' ? 'vi' : 'en'; }
    catch { return 'en'; }
  }
  t(message: MessageKey): string { return dictionaries[this.language()][message]; }
  label(code: string | null | undefined): string {
    if (!code) return this.t('notAvailable');
    const value = stateLabels[code.toLowerCase().replace(/[_ -]/g, '')];
    return value?.[this.language() === 'en' ? 0 : 1] ?? code;
  }
  number(value: number | null | undefined): string {
    return typeof value === 'number' && Number.isFinite(value) ? new Intl.NumberFormat(this.language()).format(value) : '—';
  }
  date(value: string | null | undefined): string {
    const date = value ? new Date(value) : null;
    return date && !Number.isNaN(date.valueOf()) ? new Intl.DateTimeFormat(this.language(), { dateStyle: 'medium', timeStyle: 'short' }).format(date) : '—';
  }
}
