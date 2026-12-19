import { Component, OnChanges, OnDestroy, computed, inject, input, output, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../../core/services/api.service';
import { AuthService } from '../../../core/services/auth.service';
import { LanguageService } from '../../../core/services/language.service';
import { NotificationService } from '../../../core/services/notification.service';
import { normalizeMethod, paymentMethodClass, paymentMethodLabel, paymentStatusClass, paymentStatusLabel } from './payment-labels';

type PaymentAction = 'collect' | 'noShow' | 'confirm' | 'reject' | 'refund';

interface PaymentDetails {
  order: {
    orderId: number; orderNumber: string; totalAmount: number; vatAmount: number;
    paymentMethod: string; paymentStatus: string; cashCollectionPoint?: string | null;
    amountPaid: number; amountRefunded: number; paymentExpiresAt?: string | null; paidAt?: string | null; orderStatus: string;
    viewToken?: string; receiptIssuedAt?: string | null;
  };
  refundable: number;
  canExtend: boolean;
  transactions: {
    paymentTransactionId: number; type: string; method: string; amount: number; currency: string; status: string;
    providerReference?: string | null; reason?: string | null; notes?: string | null; createdAt: string; processedBy?: string | null;
  }[];
  events: { fromStatus?: string | null; toStatus: string; details?: string | null; createdAt: string; actorName?: string | null }[];
}

/**
 * Payment panel for the order details dialog (Phase 4 of docs/PAYMENT_PLAN.md):
 * summary, actions allowed by status and permission, transactions and event timeline.
 */
@Component({
  selector: 'app-payment-panel',
  standalone: true,
  imports: [CommonModule, FormsModule],
  template: `
    <section class="rounded-2xl border border-slate-100 p-4 text-xs">
      <div class="mb-3 flex items-center justify-between gap-2">
        <h3 class="text-sm font-extrabold text-slate-800">{{ language.t('الدفع', 'Payment') }}</h3>
        <button type="button" (click)="load()" [disabled]="loading()" class="rounded-lg px-2 py-1 font-bold text-slate-500 hover:bg-slate-50" [attr.aria-label]="language.t('تحديث', 'Refresh')"><span [class.animate-spin]="loading()" class="inline-block">↻</span></button>
      </div>

      @if (!auth.hasPermission('payments.view')) {
        <p class="text-slate-500">{{ language.t('ليست لديك صلاحية مشاهدة تفاصيل الدفع.', 'You do not have permission to view payment details.') }}</p>
      } @else if (error()) {
        <p class="rounded-xl bg-rose-50 p-3 font-semibold text-rose-700">{{ error() }}</p>
      } @else if (details()) { @if (details(); as d) {
        <!-- Summary -->
        <div class="flex flex-wrap items-center gap-2">
          <span [class]="methodClass(d.order.paymentMethod)" class="rounded-full px-2.5 py-1 text-[11px] font-bold">{{ methodLabel(d.order.paymentMethod) }}</span>
          <span [class]="statusClass(d.order.paymentStatus)" class="rounded-full px-2.5 py-1 text-[11px] font-bold">{{ statusLabel(d.order.paymentStatus) }}</span>
          @if (d.order.cashCollectionPoint) {
            <span class="rounded-full bg-slate-100 px-2.5 py-1 text-[11px] font-bold text-slate-600">{{ d.order.cashCollectionPoint === 'Driver' ? language.t('يُحصّل السائق', 'Driver collects') : language.t('يُحصّل الفرع', 'Branch collects') }}</span>
          }
          @if (countdown(); as left) {
            <span class="rounded-full px-2.5 py-1 text-[11px] font-bold" [class]="left === 'expired' ? 'bg-rose-50 text-rose-700' : 'bg-orange-50 text-orange-800'">⏱ {{ left === 'expired' ? language.t('انتهت المهلة', 'Time is up') : left }}</span>
          }
        </div>
        <dl class="mt-3 grid grid-cols-3 gap-2 text-center">
          <div class="rounded-xl bg-slate-50 p-2"><dt class="text-[10px] text-slate-400">{{ language.t('الإجمالي', 'Total') }}</dt><dd class="font-black text-slate-800">{{ money(d.order.totalAmount) }}</dd></div>
          <div class="rounded-xl bg-green-50 p-2"><dt class="text-[10px] text-green-700">{{ language.t('المدفوع', 'Paid') }}</dt><dd class="font-black text-green-800">{{ money(d.order.amountPaid) }}</dd></div>
          <div class="rounded-xl bg-sky-50 p-2"><dt class="text-[10px] text-sky-700">{{ language.t('المسترد', 'Refunded') }}</dt><dd class="font-black text-sky-800">{{ money(d.order.amountRefunded) }}</dd></div>
        </dl>

        @if (d.order.receiptIssuedAt && d.order.viewToken) {
          <a [href]="'/order/' + d.order.orderId + '/receipt?t=' + d.order.viewToken" target="_blank" rel="noopener" class="mt-3 inline-flex rounded-lg bg-slate-100 px-3 py-2 font-bold text-slate-700 hover:bg-slate-200">🧾 {{ language.t('الفاتورة الضريبية', 'Tax invoice') }}</a>
        }
        @if (d.order.orderStatus === 'Completed' && (d.order.paymentStatus === 'Pending' || d.order.paymentStatus === 'AwaitingPayment')) {
          <p class="mt-3 rounded-xl bg-rose-50 p-3 font-bold text-rose-700">⚠ {{ language.t('تم تسليم الطلب لكن الدفع لم يُسجَّل بعد.', 'This order was delivered but its payment has not been recorded.') }}</p>
        }

        <!-- Actions -->
        @if (hasActions()) {
          <div class="mt-3 flex flex-wrap gap-2">
            @if (can('collect')) { <button type="button" (click)="open('collect')" class="rounded-lg bg-emerald-600 px-3 py-2 font-bold text-white hover:bg-emerald-700">{{ language.t('تحصيل النقد', 'Collect cash') }}</button> }
            @if (can('noShow')) { <button type="button" (click)="open('noShow')" class="rounded-lg bg-slate-100 px-3 py-2 font-bold text-slate-700 hover:bg-slate-200">{{ language.t('العميل لم يحضر', 'Customer no-show') }}</button> }
            @if (can('confirm')) { <button type="button" (click)="open('confirm')" class="rounded-lg bg-green-600 px-3 py-2 font-bold text-white hover:bg-green-700">{{ language.t('تأكيد الدفع', 'Confirm payment') }}</button> }
            @if (can('reject')) { <button type="button" (click)="open('reject')" class="rounded-lg bg-rose-50 px-3 py-2 font-bold text-rose-700 hover:bg-rose-100">{{ language.t('رفض', 'Reject') }}</button> }
            @if (canExtend()) { <button type="button" (click)="extend()" [disabled]="busy()" class="rounded-lg bg-orange-50 px-3 py-2 font-bold text-orange-800 hover:bg-orange-100">{{ language.t('تمديد 30 دقيقة', 'Extend 30 min') }}</button> }
            @if (canRetry()) { <button type="button" (click)="retry()" [disabled]="busy()" class="rounded-lg bg-indigo-50 px-3 py-2 font-bold text-indigo-700 hover:bg-indigo-100">{{ normalized() === 'Card' ? language.t('إعادة رابط البطاقة', 'Retry card link') : language.t('إعادة فتح الدفع', 'Reopen payment') }}</button> }
            @if (can('refund')) { <button type="button" (click)="open('refund')" class="rounded-lg bg-sky-50 px-3 py-2 font-bold text-sky-800 hover:bg-sky-100">{{ language.t('استرداد', 'Refund') }}</button> }
          </div>
        }

        <!-- Action form -->
        @if (action(); as a) {
          <form (ngSubmit)="submit()" class="mt-3 space-y-2 rounded-xl border border-slate-200 bg-slate-50 p-3">
            <p class="font-extrabold text-slate-800">{{ actionTitle(a) }}</p>
            @if (a === 'collect' || a === 'confirm' || a === 'refund') {
              <label class="block font-bold text-slate-600">{{ a === 'collect' ? language.t('المبلغ المستلم', 'Amount received') : language.t('المبلغ', 'Amount') }} (AED)
                <input type="number" min="0.01" step="0.01" [(ngModel)]="formAmount" name="amount" required dir="ltr" class="mt-1 w-full rounded-lg border border-slate-200 bg-white px-3 py-2 font-normal">
              </label>
              @if (a === 'collect' && formAmount > d.order.totalAmount) {
                <p class="text-emerald-700">{{ language.t('الباقي للعميل:', 'Change to give:') }} <b>{{ money(formAmount - d.order.totalAmount) }}</b></p>
              }
              @if (a === 'refund') {
                <p class="text-slate-500">{{ language.t('الحد الأقصى:', 'Up to:') }} {{ money(d.refundable) }}</p>
              }
            }
            @if (a === 'refund' && normalized() === 'Card') {
              <p class="text-slate-500">{{ language.t('يُعاد المبلغ إلى بطاقة العميل عبر Stripe، وقد يظهر بعد 5 إلى 14 يوم عمل.', 'The money goes back to the customer\'s card through Stripe; it can take 5–14 business days to show.') }}</p>
            }
            @if (a === 'confirm' || (a === 'refund' && normalized() !== 'Card')) {
              <label class="block font-bold text-slate-600">{{ language.t('المرجع (رقم التحويل أو الإيصال)', 'Reference (transfer or receipt number)') }}{{ referenceRequired() ? ' *' : '' }}
                <input type="text" maxlength="100" [(ngModel)]="formReference" name="reference" [required]="referenceRequired()" dir="ltr" class="mt-1 w-full rounded-lg border border-slate-200 bg-white px-3 py-2 font-normal">
              </label>
            }
            @if (a === 'reject' || a === 'refund' || a === 'noShow') {
              <label class="block font-bold text-slate-600">{{ language.t('السبب', 'Reason') }}{{ a === 'noShow' ? '' : ' *' }}
                <input type="text" maxlength="300" [(ngModel)]="formReason" name="reason" [required]="a !== 'noShow'" class="mt-1 w-full rounded-lg border border-slate-200 bg-white px-3 py-2 font-normal">
              </label>
            }
            @if (a === 'collect' || a === 'confirm') {
              <label class="block font-bold text-slate-600">{{ language.t('ملاحظات', 'Notes') }}
                <input type="text" maxlength="300" [(ngModel)]="formNotes" name="notes" class="mt-1 w-full rounded-lg border border-slate-200 bg-white px-3 py-2 font-normal">
              </label>
            }
            <div class="flex justify-end gap-2 pt-1">
              <button type="button" (click)="action.set(null)" class="rounded-lg bg-white px-3 py-2 font-bold text-slate-600 hover:bg-slate-100">{{ language.t('إلغاء', 'Cancel') }}</button>
              <button type="submit" [disabled]="busy()" class="rounded-lg bg-slate-900 px-4 py-2 font-bold text-white hover:bg-slate-800 disabled:opacity-50">{{ busy() ? language.t('جارٍ الحفظ…', 'Saving…') : language.t('تأكيد', 'Confirm') }}</button>
            </div>
          </form>
        }

        <!-- Transactions -->
        <h4 class="mb-2 mt-4 font-extrabold text-slate-700">{{ language.t('الحركات المالية', 'Transactions') }}</h4>
        <ul class="divide-y divide-slate-100 rounded-xl border border-slate-100">
          @for (t of d.transactions; track t.paymentTransactionId) {
            <li class="flex items-start justify-between gap-2 p-2.5">
              <div>
                <p class="font-bold" [class.text-sky-700]="t.type === 'Refund'" [class.text-green-700]="t.type === 'Charge'">{{ t.type === 'Refund' ? language.t('استرداد', 'Refund') : language.t('دفعة', 'Payment') }} · {{ methodLabel(t.method) }} <span class="font-normal text-slate-400">({{ transactionStatus(t.status) }})</span></p>
                <p class="text-[11px] text-slate-500">{{ formatDate(t.createdAt) }}@if (t.processedBy) { · {{ t.processedBy }} }</p>
                @if (t.providerReference) { <p class="text-[11px] text-slate-500" dir="ltr">Ref: {{ t.providerReference }}</p> }
                @if (t.reason || t.notes) { <p class="text-[11px] text-slate-500">{{ t.reason || t.notes }}</p> }
              </div>
              <b class="shrink-0" [class.text-sky-700]="t.type === 'Refund'">{{ t.type === 'Refund' ? '−' : '' }}{{ money(t.amount) }}</b>
            </li>
          } @empty {
            <li class="p-3 text-center text-slate-400">{{ language.t('لا توجد حركات بعد.', 'No transactions yet.') }}</li>
          }
        </ul>

        <!-- Timeline -->
        <h4 class="mb-2 mt-4 font-extrabold text-slate-700">{{ language.t('سجل الحالات', 'Status timeline') }}</h4>
        <ol class="space-y-2 border-s-2 border-slate-100 ps-3">
          @for (e of d.events; track $index) {
            <li>
              <p class="font-bold text-slate-700">@if (e.fromStatus) { {{ statusLabel(e.fromStatus) }} → }{{ statusLabel(e.toStatus) }}</p>
              <p class="text-[11px] text-slate-500">{{ formatDate(e.createdAt) }}@if (e.actorName) { · {{ actorLabel(e.actorName) }} }</p>
              @if (e.details) { <p class="text-[11px] text-slate-500">{{ e.details }}</p> }
            </li>
          } @empty {
            <li class="text-slate-400">{{ language.t('لا يوجد سجل.', 'No history.') }}</li>
          }
        </ol>
      } } @else {
        <p class="py-4 text-center text-slate-400">{{ language.t('جارٍ تحميل بيانات الدفع…', 'Loading payment details…') }}</p>
      }
    </section>
  `
})
export class PaymentPanelComponent implements OnChanges, OnDestroy {
  language = inject(LanguageService);
  auth = inject(AuthService);
  private api = inject(ApiService);
  private notifications = inject(NotificationService);

  orderId = input.required<number>();
  /** Emits the new payment and order status after a successful action. */
  changed = output<{ orderId: number; paymentStatus: string; orderStatus: string; amountPaid: number; amountRefunded: number; paymentExpiresAt?: string | null }>();

  details = signal<PaymentDetails | null>(null);
  loading = signal(false);
  busy = signal(false);
  error = signal('');
  action = signal<PaymentAction | null>(null);
  now = signal(Date.now());

  formAmount = 0;
  formReference = '';
  formReason = '';
  formNotes = '';

  private timer = setInterval(() => this.now.set(Date.now()), 1000);

  normalized = computed(() => normalizeMethod(this.details()?.order.paymentMethod));
  countdown = computed(() => {
    const d = this.details();
    if (!d?.order.paymentExpiresAt || d.order.paymentStatus !== 'AwaitingPayment') return null;
    const ms = new Date(d.order.paymentExpiresAt).getTime() - this.now();
    if (ms <= 0) return 'expired';
    const minutes = Math.floor(ms / 60000);
    const seconds = Math.floor((ms % 60000) / 1000);
    return `${minutes}:${String(seconds).padStart(2, '0')}`;
  });
  canExtend = computed(() => !!this.details()?.canExtend && this.auth.hasPermission('payments.confirm'));
  canRetry = computed(() => this.details()?.order.paymentStatus === 'Failed' && this.normalized() !== 'Cash' && this.auth.hasPermission('payments.confirm'));
  referenceRequired = computed(() => this.action() === 'confirm' || (this.action() === 'refund' && this.normalized() === 'WhatsApp'));
  hasActions = computed(() => (['collect', 'noShow', 'confirm', 'reject', 'refund'] as PaymentAction[]).some(a => this.can(a)) || this.canExtend() || this.canRetry());

  ngOnChanges() { this.action.set(null); this.details.set(null); this.load(); }
  ngOnDestroy() { clearInterval(this.timer); }

  load() {
    if (!this.auth.hasPermission('payments.view')) return;
    this.loading.set(true);
    this.error.set('');
    this.api.getOrderPayment(this.orderId()).subscribe({
      next: data => { this.details.set(data); this.loading.set(false); },
      error: () => { this.loading.set(false); this.error.set(this.language.t('تعذر تحميل بيانات الدفع.', 'Could not load payment details.')); }
    });
  }

  can(a: PaymentAction): boolean {
    const d = this.details();
    if (!d) return false;
    const method = this.normalized();
    const status = d.order.paymentStatus;
    const confirm = this.auth.hasPermission('payments.confirm');
    switch (a) {
      case 'collect': return confirm && method === 'Cash' && status === 'Pending';
      case 'noShow': return confirm && method === 'Cash' && status === 'Pending' && d.order.orderStatus !== 'Completed';
      case 'confirm':
      case 'reject': return confirm && method === 'WhatsApp' && status === 'AwaitingPayment';
      case 'refund': return this.auth.hasPermission('payments.refund') && d.refundable > 0 && (status === 'Paid' || status === 'PartiallyRefunded');
    }
  }

  open(a: PaymentAction) {
    const d = this.details()!;
    this.formAmount = a === 'refund' ? d.refundable : d.order.totalAmount;
    this.formReference = '';
    this.formReason = '';
    this.formNotes = '';
    this.action.set(a);
  }

  actionTitle(a: PaymentAction): string {
    const titles: Record<PaymentAction, [string, string]> = {
      collect: ['تسجيل استلام النقد', 'Record cash received'],
      noShow: ['العميل لم يحضر — سيُلغى الطلب', 'Customer no-show — the order will be cancelled'],
      confirm: ['تأكيد استلام دفعة واتساب', 'Confirm WhatsApp payment received'],
      reject: ['رفض الدفع', 'Reject payment'],
      refund: ['استرداد مبلغ', 'Refund an amount']
    };
    return this.language.t(titles[a][0], titles[a][1]);
  }

  async submit() {
    const a = this.action();
    const d = this.details();
    if (!a || !d) return;
    const id = d.order.orderId;
    const reason = this.formReason.trim();
    const reference = this.formReference.trim();
    const amount = Number(this.formAmount);

    if ((a === 'collect' || a === 'confirm' || a === 'refund') && !(amount > 0)) return this.fail(this.language.t('أدخل مبلغًا صحيحًا.', 'Enter a valid amount.'));
    if ((a === 'reject' || a === 'refund') && !reason) return this.fail(this.language.t('السبب مطلوب.', 'A reason is required.'));
    if (this.referenceRequired() && !reference) return this.fail(this.language.t('المرجع مطلوب.', 'A reference is required.'));
    if (a === 'refund' && amount > d.refundable) return this.fail(this.language.t('المبلغ أكبر من المتاح للاسترداد.', 'The amount is more than can be refunded.'));
    if (a === 'refund' && !(await this.notifications.confirm(this.language.t(`استرداد ${this.money(amount)}؟`, `Refund ${this.money(amount)}?`)))) return;
    if (a === 'noShow' && !(await this.notifications.confirm(this.language.t('سيتم إلغاء الطلب وتسجيل الرقم. متابعة؟', 'The order will be cancelled and the phone number flagged. Continue?')))) return;

    const request = {
      collect: () => this.api.collectCash(id, amount, this.formNotes.trim() || undefined),
      noShow: () => this.api.markCashNoShow(id, reason || undefined),
      confirm: () => this.api.confirmManualPayment(id, reference, amount, this.formNotes.trim() || undefined),
      reject: () => this.api.rejectManualPayment(id, reason),
      refund: () => this.api.refundPayment(id, amount, reason, reference || undefined)
    }[a]();
    this.run(request, a === 'collect' ? (res: any) => res?.extra?.change > 0 ? this.language.t(`تم. الباقي للعميل ${this.money(res.extra.change)}.`, `Done. Give ${this.money(res.extra.change)} change.`) : null : undefined);
  }

  extend() { this.run(this.api.extendPayment(this.orderId(), 30)); }
  retry() { this.run(this.api.retryPayment(this.orderId())); }

  private run(request: ReturnType<ApiService['getOrderPayment']>, message?: (res: any) => string | null) {
    this.busy.set(true);
    request.subscribe({
      next: (res: any) => {
        this.busy.set(false);
        this.action.set(null);
        this.notifications.show(message?.(res) || this.language.t('تم حفظ عملية الدفع.', 'Payment updated.'), 'success');
        this.changed.emit({ orderId: res.orderId, paymentStatus: res.paymentStatus, orderStatus: res.orderStatus, amountPaid: res.amountPaid, amountRefunded: res.amountRefunded, paymentExpiresAt: res.paymentExpiresAt });
        this.load();
      },
      error: err => {
        this.busy.set(false);
        this.fail(this.language.isEnglish() ? 'The payment action could not be completed.' : (err?.error?.message || 'تعذر تنفيذ العملية.'));
      }
    });
  }

  private fail(message: string) { this.notifications.show(message, 'error'); }

  methodLabel(method?: string | null) { return paymentMethodLabel(this.language, method); }
  methodClass(method?: string | null) { return paymentMethodClass(method); }
  statusLabel(status?: string | null) { return paymentStatusLabel(this.language, status); }
  statusClass(status?: string | null) { return paymentStatusClass(status); }
  transactionStatus(status: string) {
    const labels: Record<string, [string, string]> = { Pending: ['قيد المعالجة', 'processing'], Succeeded: ['ناجحة', 'succeeded'], Failed: ['فشلت', 'failed'] };
    return labels[status] ? this.language.t(labels[status][0], labels[status][1]) : status;
  }
  actorLabel(actor: string) {
    if (actor === 'system') return this.language.t('النظام', 'System');
    if (actor === 'provider') return this.language.t('مزود الدفع', 'Payment provider');
    if (actor === 'customer') return this.language.t('العميل', 'Customer');
    return actor;
  }
  money(value: number) { return `${Number(value || 0).toFixed(2)} ${this.language.isEnglish() ? 'AED' : 'درهم'}`; }
  formatDate(value: string) {
    const date = new Date(value);
    return Number.isFinite(date.getTime()) ? date.toLocaleString(this.language.isEnglish() ? 'en-AE' : 'ar-AE', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : value;
  }
}
