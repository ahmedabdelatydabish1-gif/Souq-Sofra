import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterModule } from '@angular/router';
import { CustomerOrdersService } from '../../../core/services/customer-orders.service';
import { LanguageService } from '../../../core/services/language.service';
import { CustomerOrderDetail, CustomerOrderStatus } from '../../../core/models/models';
import { formatDateTime, money, orderStatusLabel, orderStatusTone, paymentMethodLabel, paymentStatusLabel } from '../order-labels';

interface Step { status: CustomerOrderStatus; label: string; at?: string; state: 'done' | 'current' | 'upcoming' | 'cancelled'; }

@Component({
  selector: 'app-my-order-detail',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <section [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="min-h-screen bg-[radial-gradient(ellipse_at_top,_#fff4e8_0%,_#fffaf5_42%,_#f8f7f4_100%)] px-4 py-8 sm:px-6 sm:py-12">
      <div class="mx-auto max-w-4xl">
        <a routerLink="/account/orders" class="mb-5 inline-flex items-center gap-2 text-sm font-bold text-primaryDark hover:text-primary">
          <span aria-hidden="true">{{ language.isEnglish() ? '←' : '→' }}</span>{{ language.t('طلباتي', 'My orders') }}
        </a>

        @if (notFound()) {
          <div class="rounded-2xl border border-orange-100 bg-white p-8 text-center text-sm text-gray-600">{{ language.t('الطلب غير موجود.', 'Order not found.') }}</div>
        } @else if (!order()) {
          <div class="h-64 animate-pulse rounded-[2rem] bg-white/70"></div>
        } @else {
          @let o = order()!;
          <header class="mb-6 flex flex-wrap items-end justify-between gap-4">
            <div>
              <h1 class="font-baloo text-3xl font-black text-primaryDark">{{ language.t('طلب رقم', 'Order') }} #{{ o.orderNumber }}</h1>
              <p class="mt-1 text-sm text-gray-500">{{ date(o.createdAt) }}</p>
            </div>
            <span class="rounded-full px-3 py-1.5 text-xs font-extrabold ring-1" [ngClass]="tone(o.orderStatus)">{{ statusLabel(o.orderStatus) }}</span>
          </header>

          <!-- Step-by-step tracking -->
          <div class="mb-6 rounded-[1.8rem] border border-orange-100 bg-white p-5 shadow-sm sm:p-6">
            <h2 class="mb-5 text-sm font-extrabold text-primaryDark">{{ language.t('مراحل الطلب', 'Order progress') }}</h2>
            <ol class="relative grid gap-5 sm:gap-0" [ngClass]="{ 'sm:grid-cols-2': steps().length === 2, 'sm:grid-cols-3': steps().length === 3, 'sm:grid-cols-4': steps().length === 4, 'sm:grid-cols-5': steps().length === 5 }">
              @for (step of steps(); track step.status; let last = $last) {
                <li class="relative flex gap-3 sm:flex-col sm:items-center sm:text-center">
                  @if (!last) {
                    <span class="absolute start-[15px] top-8 h-[calc(100%-4px)] w-0.5 sm:start-[calc(50%+18px)] sm:top-[15px] sm:h-0.5 sm:w-[calc(100%-36px)]"
                      [class.bg-primary]="step.state === 'done'" [class.bg-gray-200]="step.state !== 'done'" aria-hidden="true"></span>
                  }
                  <span class="relative z-10 flex h-8 w-8 shrink-0 items-center justify-center rounded-full text-sm font-black ring-4 ring-white"
                    [ngClass]="{
                      'bg-primary text-white': step.state === 'done',
                      'bg-primary text-white animate-pulse': step.state === 'current',
                      'bg-gray-100 text-gray-400': step.state === 'upcoming',
                      'bg-rose-600 text-white': step.state === 'cancelled'
                    }">{{ step.state === 'cancelled' ? '✕' : step.state === 'upcoming' ? '' : '✓' }}</span>
                  <div class="sm:mt-2">
                    <p class="text-sm font-extrabold" [class.text-primaryDark]="step.state !== 'upcoming'" [class.text-gray-400]="step.state === 'upcoming'" [class.text-rose-700]="step.state === 'cancelled'">{{ step.label }}</p>
                    @if (step.at) { <p class="mt-0.5 text-[11px] text-gray-500">{{ date(step.at) }}</p> }
                  </div>
                </li>
              }
            </ol>
            @if (o.isActive) { <p class="mt-5 text-[11px] text-gray-400">{{ language.t('يتم تحديث الحالة تلقائياً.', 'Status updates automatically.') }}</p> }
          </div>

          <div class="grid gap-6 lg:grid-cols-5">
            <div class="space-y-3 lg:col-span-3">
              <h2 class="px-1 text-sm font-extrabold text-primaryDark">{{ language.t('الأصناف', 'Items') }}</h2>
              @for (item of o.items; track $index) {
                <div class="rounded-2xl border border-orange-100/80 bg-white p-4">
                  <div class="flex items-start justify-between gap-3">
                    <div class="min-w-0">
                      <p class="font-extrabold text-primaryDark">{{ item.quantity }}× {{ language.isEnglish() ? (item.productNameEn || item.productNameAr) : item.productNameAr }}</p>
                      @if (item.variantNameAr) { <p class="mt-0.5 text-xs text-gray-500">{{ language.t('الخيار:', 'Option:') }} {{ language.isEnglish() ? (item.variantNameEn || item.variantNameAr) : item.variantNameAr }}</p> }
                      @if (item.addons.length) { <p class="mt-0.5 text-xs text-gray-500">{{ language.t('إضافات:', 'Extras:') }} {{ addons(item.addons) }}</p> }
                    </div>
                    <p class="shrink-0 font-black text-primaryDark">{{ money(item.totalPrice) }}</p>
                  </div>
                </div>
              }
            </div>

            <aside class="space-y-4 lg:col-span-2">
              <div class="rounded-2xl bg-white p-5 text-sm shadow-sm ring-1 ring-orange-100">
                <div class="space-y-2">
                  <div class="flex justify-between text-gray-600"><span>{{ language.t('المجموع الفرعي', 'Subtotal') }}</span><span class="font-bold text-gray-900">{{ money(o.subTotal) }}</span></div>
                  <div class="flex justify-between text-gray-600"><span>{{ language.t('رسوم التوصيل', 'Delivery fee') }}</span><span class="font-bold text-gray-900">{{ money(o.deliveryFee) }}</span></div>
                  @if (o.vatAmount) { <div class="flex justify-between text-xs text-gray-500"><span>{{ language.t('شامل ضريبة القيمة المضافة', 'Incl. VAT') }}</span><span>{{ money(o.vatAmount) }}</span></div> }
                  <div class="border-t border-dashed border-orange-200 pt-2"></div>
                  <div class="flex justify-between"><span class="font-extrabold text-primaryDark">{{ language.t('الإجمالي', 'Total') }}</span><span class="text-xl font-black text-primaryDark">{{ money(o.totalAmount) }}</span></div>
                  @if (o.amountRefunded) { <div class="flex justify-between text-xs text-emerald-700"><span>{{ language.t('مسترد', 'Refunded') }}</span><span>{{ money(o.amountRefunded) }}</span></div> }
                </div>
              </div>
              <dl class="space-y-3 rounded-2xl bg-white p-5 text-sm shadow-sm ring-1 ring-orange-100">
                <div><dt class="text-xs font-bold text-gray-500">{{ o.deliveryType === 'pickup' ? language.t('الاستلام', 'Pickup') : language.t('عنوان التوصيل', 'Delivery address') }}</dt><dd class="mt-0.5 text-gray-800">{{ o.deliveryAddress }}</dd></div>
                <div><dt class="text-xs font-bold text-gray-500">{{ language.t('التواصل', 'Contact') }}</dt><dd class="mt-0.5 text-gray-800">{{ o.customerName }} · <span dir="ltr">{{ o.customerPhone }}</span></dd></div>
                <div><dt class="text-xs font-bold text-gray-500">{{ language.t('الدفع', 'Payment') }}</dt><dd class="mt-0.5 text-gray-800">{{ methodLabel(o.paymentMethod) }} · {{ payStatusLabel(o.paymentStatus) }}</dd></div>
                @if (o.notes) { <div><dt class="text-xs font-bold text-gray-500">{{ language.t('ملاحظات', 'Notes') }}</dt><dd class="mt-0.5 break-words text-gray-800">{{ o.notes }}</dd></div> }
              </dl>
              <div class="grid gap-2">
                @if (o.canReorder) {
                  <a [routerLink]="['/account/orders', o.orderId, 'reorder']" class="flex min-h-12 items-center justify-center gap-2 rounded-2xl bg-primary px-5 py-3 text-sm font-extrabold text-white shadow-lg shadow-orange-900/15 transition hover:bg-primaryDark">↻ {{ language.t('اطلب مرة أخرى', 'Order again') }}</a>
                }
                <a [routerLink]="['/order', o.orderId]" [queryParams]="{ t: o.viewToken }" class="flex min-h-11 items-center justify-center rounded-2xl bg-white px-5 py-2.5 text-xs font-extrabold text-primaryDark ring-1 ring-orange-200 transition hover:bg-orange-50">{{ language.t('صفحة الدفع والحالة', 'Payment & status page') }}</a>
                @if (o.hasReceipt) {
                  <a [routerLink]="['/order', o.orderId, 'receipt']" [queryParams]="{ t: o.viewToken }" class="flex min-h-11 items-center justify-center rounded-2xl bg-white px-5 py-2.5 text-xs font-extrabold text-primaryDark ring-1 ring-orange-200 transition hover:bg-orange-50">{{ language.t('الفاتورة الضريبية', 'Tax invoice') }}</a>
                }
              </div>
            </aside>
          </div>
        }
      </div>
    </section>
  `
})
export class MyOrderDetailComponent implements OnInit, OnDestroy {
  private route = inject(ActivatedRoute);
  private ordersApi = inject(CustomerOrdersService);
  language = inject(LanguageService);

  order = signal<CustomerOrderDetail | null>(null);
  notFound = signal(false);
  private poll?: ReturnType<typeof setInterval>;

  steps = computed<Step[]>(() => {
    const o = this.order();
    if (!o) return [];
    const reachedAt = new Map<string, string>();
    for (const entry of o.timeline) reachedAt.set(entry.status, entry.at);
    const currentIndex = o.steps.indexOf(o.orderStatus);
    // How far the order got before a cancellation.
    const lastReached = o.steps.reduce((max, status, index) => reachedAt.has(status) ? index : max, 0);

    const steps: Step[] = o.steps.map((status, index) => {
      let state: Step['state'];
      if (o.orderStatus === 'Cancelled') state = index <= lastReached ? 'done' : 'upcoming';
      else if (o.orderStatus === 'Completed' || index < currentIndex) state = 'done';
      else state = index === currentIndex ? 'current' : 'upcoming';
      return { status, label: orderStatusLabel(this.language, status, o.deliveryType), at: reachedAt.get(status), state };
    });
    if (o.orderStatus === 'Cancelled') {
      // Replace the unreached steps with one "Cancelled" step.
      return [...steps.slice(0, lastReached + 1), { status: 'Cancelled', label: orderStatusLabel(this.language, 'Cancelled'), at: reachedAt.get('Cancelled'), state: 'cancelled' }];
    }
    return steps;
  });

  ngOnInit() {
    const id = Number(this.route.snapshot.paramMap.get('id'));
    if (!Number.isInteger(id) || id <= 0) { this.notFound.set(true); return; }
    this.load(id);
    this.poll = setInterval(() => { if (this.order()?.isActive && !document.hidden) this.load(id); }, 20000);
  }

  ngOnDestroy() { if (this.poll) clearInterval(this.poll); }

  private load(id: number) {
    this.ordersApi.get(id).subscribe({
      next: order => this.order.set(order),
      error: error => { if (error?.status === 404) this.notFound.set(true); }
    });
  }

  statusLabel(status: string) { return orderStatusLabel(this.language, status, this.order()?.deliveryType); }
  tone(status: string) { return orderStatusTone(status); }
  money(value: number) { return money(this.language, value); }
  date(iso: string) { return formatDateTime(this.language, iso); }
  methodLabel(method: string) { return paymentMethodLabel(this.language, method); }
  payStatusLabel(status: string) { return paymentStatusLabel(this.language, status); }
  addons(list: { nameAr: string; nameEn: string; price: number }[]) {
    return list.map(a => this.language.isEnglish() ? (a.nameEn || a.nameAr) : a.nameAr).join(this.language.isEnglish() ? ', ' : '، ');
  }
}
