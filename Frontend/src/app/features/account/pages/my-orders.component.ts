import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterModule } from '@angular/router';
import { CustomerAuthService } from '../../../core/services/customer-auth.service';
import { CustomerOrdersService } from '../../../core/services/customer-orders.service';
import { LanguageService } from '../../../core/services/language.service';
import { CustomerOrderSummary } from '../../../core/models/models';
import { formatDateTime, money, orderStatusLabel, orderStatusTone } from '../order-labels';

type Scope = 'active' | 'past';

@Component({
  selector: 'app-my-orders',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <section [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="min-h-screen bg-[radial-gradient(ellipse_at_top,_#fff4e8_0%,_#fffaf5_42%,_#f8f7f4_100%)] px-4 py-8 sm:px-6 sm:py-12">
      <div class="mx-auto max-w-4xl">
        <header class="mb-8 flex flex-wrap items-end justify-between gap-4">
          <div class="flex items-center gap-4">
            @if (auth.customer()?.avatarUrl) {
              <img [src]="auth.customer()!.avatarUrl" alt="" referrerpolicy="no-referrer" class="h-14 w-14 rounded-2xl object-cover ring-2 ring-orange-100">
            } @else {
              <span class="flex h-14 w-14 items-center justify-center rounded-2xl bg-orange-100 text-2xl" aria-hidden="true">🧾</span>
            }
            <div>
              <p class="text-xs font-bold text-primary">{{ language.t('أهلاً', 'Hi') }} {{ auth.customer()?.fullName }}</p>
              <h1 class="font-baloo text-3xl font-black tracking-tight text-primaryDark sm:text-4xl">{{ language.t('طلباتي', 'My orders') }}</h1>
            </div>
          </div>
          <button type="button" (click)="logout()" class="rounded-xl px-3 py-2 text-xs font-bold text-gray-500 transition hover:bg-rose-50 hover:text-rose-600">{{ language.t('تسجيل الخروج', 'Sign out') }}</button>
        </header>

        <div role="tablist" class="mb-6 inline-grid grid-cols-2 gap-1 rounded-2xl border border-orange-100 bg-white p-1 shadow-sm">
          @for (tab of tabs; track tab) {
            <button type="button" role="tab" [attr.aria-selected]="scope() === tab" (click)="select(tab)"
              [class.bg-primary]="scope() === tab" [class.text-white]="scope() === tab" [class.text-primaryDark]="scope() !== tab"
              class="min-w-32 rounded-xl px-4 py-2.5 text-sm font-extrabold transition">
              {{ tab === 'active' ? language.t('طلبات جارية', 'In progress') : language.t('طلبات سابقة', 'Past orders') }}
            </button>
          }
        </div>

        @if (loading() && !orders().length) {
          <div class="space-y-3">
            @for (i of [1,2,3]; track i) { <div class="h-28 animate-pulse rounded-[1.6rem] bg-white/70"></div> }
          </div>
        } @else if (error()) {
          <div role="alert" class="rounded-2xl border border-rose-100 bg-rose-50 p-5 text-sm text-rose-700">
            {{ language.t('تعذر تحميل الطلبات.', 'Could not load your orders.') }}
            <button type="button" (click)="load(true)" class="ms-2 font-bold underline">{{ language.t('إعادة المحاولة', 'Try again') }}</button>
          </div>
        } @else if (!orders().length) {
          <div class="rounded-[2rem] border border-orange-100 bg-white px-6 py-14 text-center shadow-sm">
            <div class="mx-auto mb-4 flex h-20 w-20 items-center justify-center rounded-[1.6rem] bg-orange-50 text-4xl" aria-hidden="true">{{ scope() === 'active' ? '🍳' : '📦' }}</div>
            <h2 class="font-baloo text-xl font-black text-primaryDark">{{ scope() === 'active' ? language.t('لا توجد طلبات جارية', 'No orders in progress') : language.t('لا توجد طلبات سابقة بعد', 'No past orders yet') }}</h2>
            <a routerLink="/menu" class="mt-6 inline-flex min-h-11 items-center rounded-2xl bg-primary px-6 py-3 text-sm font-extrabold text-white shadow-lg shadow-orange-900/15 transition hover:bg-primaryDark">{{ language.t('اطلب الآن', 'Order now') }}</a>
          </div>
        } @else {
          <ul class="space-y-3">
            @for (order of orders(); track order.orderId) {
              <li>
                <article class="rounded-[1.6rem] border border-orange-100/80 bg-white p-4 shadow-[0_12px_35px_-28px_rgba(67,45,26,.38)] transition hover:border-orange-200 sm:p-5">
                  <div class="flex flex-wrap items-start justify-between gap-3">
                    <a [routerLink]="['/account/orders', order.orderId]" class="min-w-0 flex-1">
                      <div class="flex flex-wrap items-center gap-2">
                        <h2 class="font-baloo text-lg font-extrabold text-primaryDark">{{ language.t('طلب رقم', 'Order') }} #{{ order.orderNumber }}</h2>
                        <span class="rounded-full px-2.5 py-1 text-[11px] font-extrabold ring-1" [ngClass]="tone(order.orderStatus)">{{ statusLabel(order) }}</span>
                        @if (order.actions.paymentProblem) {
                          <span class="rounded-full bg-rose-50 px-2.5 py-1 text-[11px] font-extrabold text-rose-700 ring-1 ring-rose-200">{{ language.t('لم يكتمل الدفع', 'Payment not completed') }}</span>
                        } @else if (order.actions.needsConfirmation) {
                          <span class="rounded-full bg-amber-50 px-2.5 py-1 text-[11px] font-extrabold text-amber-800 ring-1 ring-amber-200">{{ order.paymentMethod === 'Card' ? language.t('مدفوع · بانتظار تأكيدك', 'Paid · awaiting your confirmation') : language.t('بانتظار تأكيدك على واتساب', 'Awaiting your WhatsApp confirmation') }}</span>
                        }
                      </div>
                      <p class="mt-1 text-xs text-gray-500">{{ date(order.createdAt) }} · {{ order.itemCount }} {{ language.t('صنف', 'items') }}</p>
                      <p class="mt-2 line-clamp-1 text-sm text-gray-700">{{ itemsLabel(order) }}</p>
                    </a>
                    <div class="text-end">
                      <p class="text-lg font-black text-primaryDark">{{ money(order.totalAmount) }}</p>
                    </div>
                  </div>
                  <div class="mt-4 flex flex-wrap items-center justify-end gap-2 border-t border-dashed border-orange-100 pt-3">
                    <a [routerLink]="['/account/orders', order.orderId]" class="rounded-xl px-3.5 py-2 text-xs font-extrabold text-primaryDark ring-1 ring-orange-200 transition hover:bg-orange-50">
                      {{ order.actions.paymentProblem || order.actions.needsConfirmation ? language.t('اتخذ إجراء', 'Take action') : order.isActive ? language.t('تتبع الطلب', 'Track order') : language.t('التفاصيل', 'Details') }}
                    </a>
                    @if (order.canReorder) {
                      <a [routerLink]="['/account/orders', order.orderId, 'reorder']" class="rounded-xl bg-primary px-3.5 py-2 text-xs font-extrabold text-white shadow-sm transition hover:bg-primaryDark">↻ {{ language.t('اطلب مرة أخرى', 'Order again') }}</a>
                    }
                  </div>
                </article>
              </li>
            }
          </ul>
          @if (orders().length < total()) {
            <div class="mt-6 text-center">
              <button type="button" (click)="loadMore()" [disabled]="loading()" class="rounded-2xl bg-white px-6 py-3 text-sm font-extrabold text-primaryDark shadow-sm ring-1 ring-orange-200 transition hover:bg-orange-50 disabled:opacity-50">
                {{ loading() ? language.t('جارٍ التحميل…', 'Loading…') : language.t('عرض المزيد', 'Show more') }}
              </button>
            </div>
          }
        }
      </div>
    </section>
  `
})
export class MyOrdersComponent implements OnInit, OnDestroy {
  auth = inject(CustomerAuthService);
  private ordersApi = inject(CustomerOrdersService);
  private router = inject(Router);
  language = inject(LanguageService);

  readonly tabs: Scope[] = ['active', 'past'];
  scope = signal<Scope>('active');
  orders = signal<CustomerOrderSummary[]>([]);
  total = signal(0);
  loading = signal(false);
  error = signal(false);
  private page = 1;
  private poll?: ReturnType<typeof setInterval>;

  ngOnInit() {
    this.load(true, true);
    // Keep in-progress orders fresh while the page is open.
    this.poll = setInterval(() => { if (this.scope() === 'active' && !document.hidden) this.load(true); }, 30000);
  }

  ngOnDestroy() { if (this.poll) clearInterval(this.poll); }

  select(scope: Scope) {
    if (this.scope() === scope) return;
    this.scope.set(scope);
    this.orders.set([]);
    this.load(true);
  }

  load(reset: boolean, firstLoad = false) {
    if (reset) this.page = 1;
    this.loading.set(true);
    this.error.set(false);
    const scope = this.scope();
    this.ordersApi.list(scope, this.page, 10).subscribe({
      next: result => {
        if (scope !== this.scope()) return;
        this.total.set(result.total);
        this.orders.set(reset ? result.items : [...this.orders(), ...result.items]);
        this.loading.set(false);
        // Nothing in progress? Open the history tab instead of an empty screen.
        if (firstLoad && scope === 'active' && result.total === 0) this.select('past');
      },
      error: () => { this.loading.set(false); this.error.set(true); }
    });
  }

  loadMore() { this.page++; this.load(false); }

  logout() { this.auth.logout().subscribe(() => this.router.navigateByUrl('/')); }

  statusLabel(order: CustomerOrderSummary) { return orderStatusLabel(this.language, order.orderStatus, order.deliveryType); }
  tone(status: string) { return orderStatusTone(status); }
  money(value: number) { return money(this.language, value); }
  date(iso: string) { return formatDateTime(this.language, iso); }
  itemsLabel(order: CustomerOrderSummary): string {
    const names = order.items.map(item => `${item.quantity}× ${this.language.isEnglish() ? (item.productNameEn || item.productNameAr) : item.productNameAr}`);
    const more = order.itemCount - order.items.reduce((sum, item) => sum + item.quantity, 0);
    return names.join(this.language.isEnglish() ? ', ' : '، ') + (more > 0 ? ` +${more}` : '');
  }
}
