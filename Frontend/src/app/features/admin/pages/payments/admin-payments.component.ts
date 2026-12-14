import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../../../core/services/api.service';
import { AuthService } from '../../../../core/services/auth.service';
import { LanguageService } from '../../../../core/services/language.service';
import { AdminSidebarComponent } from '../../components/admin-sidebar/admin-sidebar.component';
import { PaymentPanelComponent } from '../../shared/payment-panel.component';
import { paymentMethodClass, paymentMethodLabel, paymentStatusClass, paymentStatusLabel } from '../../shared/payment-labels';

type QueueKey = 'whatsapp-awaiting' | 'cash-uncollected' | 'completed-unpaid' | 'failed';

interface QueueOrder {
  orderId: number; orderNumber: string; customerName: string; customerPhone: string; totalAmount: number;
  paymentMethod: string; paymentStatus: string; cashCollectionPoint?: string | null; paymentExpiresAt?: string | null;
  orderStatus: string; createdAt: string;
}

/** Payments work queues and daily reports (Phase 4 of docs/PAYMENT_PLAN.md). */
@Component({
  selector: 'app-admin-payments',
  standalone: true,
  imports: [CommonModule, FormsModule, AdminSidebarComponent, PaymentPanelComponent],
  template: `
    <div class="min-h-screen bg-[#f7f8fa] font-cairo" [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'">
      <app-admin-sidebar />
      <main class="min-w-0 flex-1 px-4 pb-10 pt-20 sm:px-6 lg:mr-64 lg:px-8">
        <header class="mb-6 flex flex-col justify-between gap-4 sm:flex-row sm:items-center">
          <div>
            <h1 class="text-2xl font-black text-slate-900 sm:text-3xl">{{ language.t('المدفوعات', 'Payments') }}</h1>
            <p class="mt-1 text-sm text-slate-500">{{ language.t('طلبات تنتظر إجراء، وتقارير الدفع اليومية.', 'Orders waiting for action, and daily payment reports.') }}</p>
          </div>
          <button type="button" (click)="refresh()" class="inline-flex min-h-11 items-center gap-2 self-start rounded-xl border border-slate-200 bg-white px-4 text-sm font-bold text-slate-700 shadow-sm hover:border-orange-200 sm:self-auto">↻ {{ language.t('تحديث', 'Refresh') }}</button>
        </header>

        <!-- Queues -->
        <section class="mb-6 rounded-2xl border border-slate-100 bg-white shadow-sm">
          <div class="flex gap-1.5 overflow-x-auto border-b border-slate-100 p-3">
            @for (q of queues; track q.key) {
              <button type="button" (click)="selectQueue(q.key)" class="shrink-0 rounded-xl px-3.5 py-2 text-xs font-bold transition"
                [class]="queue() === q.key ? 'bg-orange-600 text-white' : 'bg-slate-100 text-slate-600 hover:bg-slate-200'">
                {{ language.t(q.ar, q.en) }} ({{ counts()[q.key] ?? '…' }})
              </button>
            }
          </div>
          <div class="overflow-x-auto">
            <table class="w-full min-w-[760px] text-right text-sm">
              <thead class="bg-slate-50 text-xs font-bold text-slate-500">
                <tr>
                  <th class="px-4 py-3">{{ language.t('الطلب', 'Order') }}</th>
                  <th class="px-4 py-3">{{ language.t('العميل', 'Customer') }}</th>
                  <th class="px-4 py-3">{{ language.t('الإجمالي', 'Total') }}</th>
                  <th class="px-4 py-3">{{ language.t('الدفع', 'Payment') }}</th>
                  <th class="px-4 py-3">{{ queue() === 'whatsapp-awaiting' ? language.t('الوقت المتبقي', 'Time left') : language.t('حالة الطلب', 'Order status') }}</th>
                  <th class="px-4 py-3"></th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-100">
                @for (o of rows(); track o.orderId) {
                  <tr class="hover:bg-orange-50/40">
                    <td class="px-4 py-3"><b>#{{ o.orderNumber }}</b><span class="block text-[11px] text-slate-400">{{ formatDate(o.createdAt) }}</span></td>
                    <td class="px-4 py-3"><b class="block text-slate-800">{{ o.customerName }}</b><span class="text-xs text-slate-500" dir="ltr">{{ o.customerPhone }}</span></td>
                    <td class="px-4 py-3 font-black text-orange-800">{{ money(o.totalAmount) }}</td>
                    <td class="px-4 py-3"><span [class]="methodClass(o.paymentMethod)" class="rounded-full px-2 py-0.5 text-[11px] font-bold">{{ methodLabel(o.paymentMethod) }}</span> <span [class]="statusClass(o.paymentStatus)" class="rounded-full px-2 py-0.5 text-[11px] font-bold">{{ statusLabel(o.paymentStatus) }}</span></td>
                    <td class="px-4 py-3 text-xs font-bold">
                      @if (queue() === 'whatsapp-awaiting') {
                        <span [class.text-rose-600]="isUrgent(o)" [class.text-slate-700]="!isUrgent(o)">⏱ {{ timeLeft(o) }}</span>
                      } @else { {{ o.orderStatus }} }
                    </td>
                    <td class="px-4 py-3 text-center"><button type="button" (click)="selected.set(o)" class="rounded-lg bg-orange-50 px-3 py-2 text-xs font-bold text-orange-800 hover:bg-orange-100">{{ language.t('فتح', 'Open') }}</button></td>
                  </tr>
                } @empty {
                  <tr><td colspan="6" class="px-4 py-12 text-center text-sm text-slate-400">{{ loadingQueue() ? language.t('جارٍ التحميل…', 'Loading…') : language.t('لا توجد طلبات هنا. 👍', 'Nothing waiting here. 👍') }}</td></tr>
                }
              </tbody>
            </table>
          </div>
        </section>

        <!-- Reports -->
        @if (auth.hasPermission('payments.reports')) {
          <section class="rounded-2xl border border-slate-100 bg-white p-4 shadow-sm sm:p-5">
            <div class="mb-4 flex flex-wrap items-end justify-between gap-3">
              <h2 class="font-extrabold text-slate-800">{{ language.t('تقرير المدفوعات اليومي', 'Daily payments report') }}</h2>
              <label class="text-xs font-bold text-slate-600">{{ language.t('اليوم', 'Day') }}
                <input type="date" [ngModel]="reportDate()" (ngModelChange)="reportDate.set($event); loadReports()" class="ms-2 rounded-lg border border-slate-200 px-3 py-2 text-sm">
              </label>
            </div>

            @if (daily(); as d) {
              <div class="grid gap-3 sm:grid-cols-3">
                <div class="rounded-2xl bg-green-50 p-4"><p class="text-xs font-bold text-green-700">{{ language.t('المحصّل', 'Collected') }}</p><p class="mt-1 text-xl font-black text-green-900">{{ money(d.collected) }}</p></div>
                <div class="rounded-2xl bg-sky-50 p-4"><p class="text-xs font-bold text-sky-700">{{ language.t('المسترد', 'Refunded') }}</p><p class="mt-1 text-xl font-black text-sky-900">{{ money(d.refunded) }}</p></div>
                <div class="rounded-2xl bg-slate-50 p-4"><p class="text-xs font-bold text-slate-600">{{ language.t('الصافي', 'Net') }}</p><p class="mt-1 text-xl font-black text-slate-900">{{ money(d.net) }}</p></div>
              </div>

              <h3 class="mb-2 mt-5 text-sm font-extrabold text-slate-700">{{ language.t('حسب طريقة الدفع', 'By payment method') }}</h3>
              <div class="overflow-x-auto"><table class="w-full text-right text-xs">
                <thead class="bg-slate-50 text-slate-500"><tr>
                  <th class="px-3 py-2">{{ language.t('الطريقة', 'Method') }}</th><th class="px-3 py-2">{{ language.t('عدد الدفعات', 'Payments') }}</th><th class="px-3 py-2">{{ language.t('المحصّل', 'Collected') }}</th><th class="px-3 py-2">{{ language.t('عدد الاستردادات', 'Refunds') }}</th><th class="px-3 py-2">{{ language.t('المسترد', 'Refunded') }}</th><th class="px-3 py-2">{{ language.t('الصافي', 'Net') }}</th>
                </tr></thead>
                <tbody class="divide-y divide-slate-100">
                  @for (m of d.byMethod; track m.method) {
                    <tr><td class="px-3 py-2 font-bold">{{ methodLabel(m.method) }}</td><td class="px-3 py-2">{{ m.payments }}</td><td class="px-3 py-2">{{ money(m.collected) }}</td><td class="px-3 py-2">{{ m.refunds }}</td><td class="px-3 py-2">{{ money(m.refunded) }}</td><td class="px-3 py-2 font-bold">{{ money(m.net) }}</td></tr>
                  }
                </tbody>
              </table></div>

              <h3 class="mb-2 mt-5 text-sm font-extrabold text-slate-700">{{ language.t('طلبات منتهية أو فشل دفعها', 'Expired or failed orders') }} ({{ d.problems.length }})</h3>
              <ul class="divide-y divide-slate-100 rounded-xl border border-slate-100 text-xs">
                @for (p of d.problems; track p.orderId) {
                  <li class="flex items-center justify-between gap-2 p-2.5"><span><b>#{{ p.orderNumber }}</b> · {{ p.customerName }} · {{ methodLabel(p.paymentMethod) }}</span><span class="flex items-center gap-2"><span [class]="statusClass(p.paymentStatus)" class="rounded-full px-2 py-0.5 font-bold">{{ statusLabel(p.paymentStatus) }}</span><b>{{ money(p.totalAmount) }}</b></span></li>
                } @empty { <li class="p-3 text-center text-slate-400">{{ language.t('لا يوجد.', 'None.') }}</li> }
              </ul>
            }

            @if (cash(); as c) {
              <h3 class="mb-2 mt-6 text-sm font-extrabold text-slate-700">{{ language.t('مطابقة النقد', 'Cash reconciliation') }}</h3>
              <div class="grid gap-3 lg:grid-cols-3">
                <div class="rounded-xl border border-slate-100 p-3 text-xs">
                  <p class="mb-2 font-bold text-slate-600">{{ language.t('حسب نقطة التحصيل', 'By collection point') }}</p>
                  @for (row of c.byCollectionPoint; track row.collectionPoint) {
                    <p class="flex justify-between py-1"><span>{{ pointLabel(row.collectionPoint) }}</span><b>{{ money(row.collected - row.refunded) }}</b></p>
                  } @empty { <p class="text-slate-400">{{ language.t('لا يوجد.', 'None.') }}</p> }
                </div>
                <div class="rounded-xl border border-slate-100 p-3 text-xs">
                  <p class="mb-2 font-bold text-slate-600">{{ language.t('المبلغ المطلوب تسليمه لكل موظف', 'Cash to hand in per staff member') }}</p>
                  @for (row of c.byStaff; track row.userId) {
                    <p class="flex justify-between py-1"><span>{{ row.name }}</span><b>{{ money(row.handIn) }}</b></p>
                  } @empty { <p class="text-slate-400">{{ language.t('لا يوجد.', 'None.') }}</p> }
                </div>
                <div class="rounded-xl border border-amber-100 bg-amber-50/50 p-3 text-xs">
                  <p class="mb-2 font-bold text-amber-800">{{ language.t('نقد لم يُحصّل بعد', 'Cash not yet collected') }}</p>
                  @for (row of c.outstanding; track row.collectionPoint) {
                    <p class="flex justify-between py-1"><span>{{ pointLabel(row.collectionPoint) }} ({{ row.orders }})</span><b>{{ money(row.amount) }}</b></p>
                  } @empty { <p class="text-slate-400">{{ language.t('لا يوجد.', 'None.') }}</p> }
                </div>
              </div>
            }
          </section>
        }
      </main>

      @if (selected(); as o) {
        <div class="fixed inset-0 z-[100] flex items-center justify-center bg-slate-950/55 p-3 backdrop-blur-sm" (click)="closeSelected()">
          <section role="dialog" aria-modal="true" class="max-h-[92vh] w-full max-w-lg overflow-y-auto rounded-3xl bg-white p-5 shadow-2xl" (click)="$event.stopPropagation()">
            <div class="mb-3 flex items-start justify-between">
              <div><h2 class="text-lg font-black text-slate-900">#{{ o.orderNumber }}</h2><p class="text-xs text-slate-500">{{ o.customerName }} · <span dir="ltr">{{ o.customerPhone }}</span></p></div>
              <button type="button" (click)="closeSelected()" class="flex h-9 w-9 items-center justify-center rounded-full bg-slate-100 text-slate-500 hover:bg-slate-200" [attr.aria-label]="language.t('إغلاق', 'Close')">×</button>
            </div>
            <app-payment-panel [orderId]="o.orderId" (changed)="dirty = true" />
          </section>
        </div>
      }
    </div>
  `
})
export class AdminPaymentsComponent implements OnInit, OnDestroy {
  language = inject(LanguageService);
  auth = inject(AuthService);
  private api = inject(ApiService);

  readonly queues: { key: QueueKey; ar: string; en: string }[] = [
    { key: 'whatsapp-awaiting', ar: 'واتساب بانتظار التأكيد', en: 'WhatsApp to confirm' },
    { key: 'cash-uncollected', ar: 'نقد لم يُحصّل', en: 'Cash not collected' },
    { key: 'completed-unpaid', ar: 'سُلّم بدون دفع', en: 'Delivered unpaid' },
    { key: 'failed', ar: 'دفع فاشل', en: 'Failed payments' }
  ];

  queue = signal<QueueKey>('whatsapp-awaiting');
  rows = signal<QueueOrder[]>([]);
  counts = signal<Partial<Record<QueueKey, number>>>({});
  loadingQueue = signal(false);
  selected = signal<QueueOrder | null>(null);
  reportDate = signal(new Date(Date.now() + 4 * 3600_000).toISOString().slice(0, 10));
  daily = signal<any>(null);
  cash = signal<any>(null);
  now = signal(Date.now());
  dirty = false;

  private timer = setInterval(() => this.now.set(Date.now()), 1000);
  private poller = setInterval(() => { if (!this.selected()) this.loadQueues(); }, 30_000);

  ngOnInit() { this.refresh(); }
  ngOnDestroy() { clearInterval(this.timer); clearInterval(this.poller); }

  refresh() { this.loadQueues(); this.loadReports(); }

  selectQueue(key: QueueKey) { this.queue.set(key); this.loadQueues(); }

  loadQueues() {
    this.loadingQueue.set(true);
    for (const q of this.queues) {
      this.api.getPaymentQueue(q.key).subscribe({
        next: data => {
          this.counts.update(c => ({ ...c, [q.key]: data.length }));
          if (q.key === this.queue()) { this.rows.set(data); this.loadingQueue.set(false); }
        },
        error: () => { if (q.key === this.queue()) this.loadingQueue.set(false); }
      });
    }
  }

  loadReports() {
    if (!this.auth.hasPermission('payments.reports')) return;
    const date = this.reportDate() || undefined;
    this.api.getDailyPaymentsReport(date).subscribe({ next: d => this.daily.set(d), error: () => this.daily.set(null) });
    this.api.getCashReport(date).subscribe({ next: c => this.cash.set(c), error: () => this.cash.set(null) });
  }

  closeSelected() {
    this.selected.set(null);
    if (this.dirty) { this.dirty = false; this.refresh(); }
  }

  timeLeft(o: QueueOrder): string {
    if (!o.paymentExpiresAt) return '—';
    const ms = new Date(o.paymentExpiresAt).getTime() - this.now();
    if (ms <= 0) return this.language.t('انتهت المهلة', 'Time is up');
    const m = Math.floor(ms / 60000);
    return `${m}:${String(Math.floor((ms % 60000) / 1000)).padStart(2, '0')}`;
  }
  isUrgent(o: QueueOrder): boolean {
    return !!o.paymentExpiresAt && new Date(o.paymentExpiresAt).getTime() - this.now() < 10 * 60000;
  }

  pointLabel(point?: string | null) {
    if (point === 'Driver') return this.language.t('السائق', 'Driver');
    if (point === 'Branch') return this.language.t('الفرع', 'Branch');
    return this.language.t('غير محدد', 'Unknown');
  }
  methodLabel(m?: string | null) { return paymentMethodLabel(this.language, m); }
  methodClass(m?: string | null) { return paymentMethodClass(m); }
  statusLabel(s?: string | null) { return paymentStatusLabel(this.language, s); }
  statusClass(s?: string | null) { return paymentStatusClass(s); }
  money(v: number) { return `${Number(v || 0).toFixed(2)} ${this.language.isEnglish() ? 'AED' : 'درهم'}`; }
  formatDate(v: string) {
    const d = new Date(v);
    return Number.isFinite(d.getTime()) ? d.toLocaleString(this.language.isEnglish() ? 'en-AE' : 'ar-AE', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : v;
  }
}
