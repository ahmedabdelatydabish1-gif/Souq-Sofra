import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterModule } from '@angular/router';
import { ApiService, PaymentIssue } from '../../../../core/services/api.service';
import { CustomerAuthService } from '../../../../core/services/customer-auth.service';
import { LanguageService } from '../../../../core/services/language.service';
import { WhatsAppService } from '../../../../core/services/whatsapp.service';
import { RecentOrdersService } from '../../../../core/services/recent-orders.service';
import { OrderTracking } from '../../../../core/models/models';
import { catchError, of, switchMap } from 'rxjs';

type View = 'checking' | 'paid' | 'confirmed' | 'failed' | 'slow' | 'missing';

/**
 * Where the customer lands after the card page (/payment/success or /payment/cancel ?orderId=&t=&reason=),
 * and after any card error at checkout (reason=session_error). The result comes from the server (the provider's
 * webhook), never from which URL we landed on.
 *  - Paid: "payment succeeded, but the order is not confirmed yet" + Confirm Order via WhatsApp.
 *  - Not paid: the order is kept; offer My Orders (retry / change method / cancel) or a WhatsApp chat about the problem.
 */
@Component({
  selector: 'app-payment-return',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <main [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="min-h-[70vh] bg-[radial-gradient(ellipse_at_top,_#fff4e8_0%,_#fffaf5_42%,_#f8f7f4_100%)] px-4 py-10 sm:py-16">
      <div class="mx-auto max-w-lg">
        @switch (view()) {
          @case ('checking') {
            <div class="rounded-[2rem] border border-orange-100 bg-white p-10 text-center shadow-sm">
              <div class="mx-auto mb-4 h-10 w-10 animate-spin rounded-full border-4 border-orange-100 border-t-primary" aria-hidden="true"></div>
              <p class="text-sm font-bold text-primaryDark" role="status">{{ language.t('جارٍ التحقق من حالة الدفع…', 'Checking your payment status…') }}</p>
            </div>
          }
          @case ('missing') {
            <div class="rounded-[2rem] border border-rose-100 bg-white p-8 text-center shadow-sm">
              <p class="font-bold text-gray-900">{{ language.t('لم نجد هذا الطلب', 'We could not find this order') }}</p>
              <a routerLink="/account/orders" class="mt-5 inline-flex rounded-xl bg-primary px-5 py-2.5 text-sm font-bold text-white">{{ language.t('طلباتي', 'My orders') }}</a>
            </div>
          }
          @case ('paid') {
            <div class="overflow-hidden rounded-[2rem] border border-amber-200 bg-white shadow-[0_28px_72px_-38px_rgba(104,55,18,.52)]">
              <div class="bg-emerald-600 px-6 py-5 text-white">
                <p class="flex items-center gap-2 text-sm font-extrabold"><span aria-hidden="true">✓</span>{{ language.t('تم الدفع بنجاح', 'Payment successful') }}</p>
                <p class="mt-1 text-xs text-emerald-50">{{ language.t('طلب رقم', 'Order') }} #{{ order()?.orderNumber }} · {{ order()?.amountPaid }} {{ currency() }}</p>
              </div>
              <div class="space-y-5 p-6">
                <div role="alert" class="rounded-2xl border border-amber-200 bg-amber-50 p-4">
                  <p class="font-extrabold text-amber-900">{{ language.t('طلبك لم يتأكد بعد', 'Your order is not confirmed yet') }}</p>
                  <p class="mt-1 text-sm leading-6 text-amber-900/90">{{ language.t('تم استلام المبلغ، لكن يجب تأكيد الطلب مع المطعم على واتساب حتى نبدأ التجهيز.', 'We received your payment, but you need to confirm the order with the restaurant on WhatsApp before we start preparing it.') }}</p>
                </div>
                <button type="button" (click)="confirm()" [disabled]="busy()" class="flex min-h-14 w-full items-center justify-center gap-2 rounded-2xl bg-[#16834b] px-5 py-3.5 text-base font-extrabold text-white shadow-lg shadow-emerald-900/15 transition hover:bg-[#116b3d] disabled:opacity-60">
                  <span aria-hidden="true">💬</span>{{ busy() ? language.t('جارٍ الفتح…', 'Opening…') : language.t('تأكيد الطلب عبر واتساب', 'Confirm Order via WhatsApp') }}
                </button>
                @if (error()) { <p role="alert" class="text-center text-xs font-bold text-rose-600">{{ error() }}</p> }
                <a [routerLink]="ordersLink()" [queryParams]="ordersQuery()" class="block text-center text-xs font-bold text-primaryDark underline">{{ language.t('تأكيد لاحقاً من صفحة طلباتي', 'Confirm later from My orders') }}</a>
              </div>
            </div>
          }
          @case ('confirmed') {
            <div class="rounded-[2rem] border border-emerald-200 bg-white p-8 text-center shadow-sm">
              <p class="text-lg font-black text-emerald-700">✓ {{ language.t('تم الدفع وتأكيد الطلب', 'Paid and confirmed') }}</p>
              <a [routerLink]="['/order', orderId]" [queryParams]="{ t: token }" class="mt-5 inline-flex rounded-xl bg-primary px-5 py-2.5 text-sm font-bold text-white">{{ language.t('تابع حالة الطلب', 'Follow your order') }}</a>
            </div>
          }
          @case ('slow') {
            <div class="rounded-[2rem] border border-orange-100 bg-white p-8 text-center shadow-sm">
              <p class="font-bold text-gray-900">{{ language.t('ما زلنا ننتظر تأكيد الدفع من البنك', 'Still waiting for the bank to confirm your payment') }}</p>
              <p class="mt-2 text-sm text-gray-500">{{ language.t('سيتحدث طلبك تلقائياً. لن يتم خصم المبلغ مرتين.', 'Your order will update on its own. You will not be charged twice.') }}</p>
              <div class="mt-5 flex flex-wrap justify-center gap-2">
                <button type="button" (click)="startChecking()" class="rounded-xl bg-primary px-5 py-2.5 text-sm font-bold text-white">{{ language.t('تحقق مرة أخرى', 'Check again') }}</button>
                <a [routerLink]="ordersLink()" [queryParams]="ordersQuery()" class="rounded-xl px-5 py-2.5 text-sm font-bold text-primaryDark ring-1 ring-orange-200">{{ language.t('طلباتي', 'My orders') }}</a>
              </div>
            </div>
          }
          @case ('failed') {
            <div class="overflow-hidden rounded-[2rem] border border-rose-200 bg-white shadow-[0_28px_72px_-38px_rgba(104,55,18,.52)]">
              <div class="bg-rose-600 px-6 py-5 text-white">
                <p class="text-sm font-extrabold">{{ language.t('لم يكتمل الدفع', 'Payment was not completed') }}</p>
                <p class="mt-1 text-xs text-rose-50">{{ issueText() }}</p>
              </div>
              <div class="space-y-4 p-6">
                <p class="text-sm leading-6 text-gray-600">
                  {{ language.t('لم يتم خصم أي مبلغ. حفظنا طلبك رقم', 'You were not charged. We saved your order') }} <strong>#{{ order()?.orderNumber }}</strong>
                  ({{ order()?.totalAmount }} {{ currency() }}). {{ language.t('اختر ما تريد فعله:', 'Choose what to do next:') }}
                </p>
                <a [routerLink]="ordersLink()" [queryParams]="ordersQuery()" class="flex min-h-14 w-full items-center gap-3 rounded-2xl bg-primary px-5 py-3 text-white shadow-lg shadow-orange-900/15 transition hover:bg-primaryDark">
                  <span class="text-xl" aria-hidden="true">🧾</span>
                  <span class="text-start"><span class="block text-sm font-extrabold">{{ language.t('الذهاب إلى طلباتي', 'Go to My orders') }}</span><span class="block text-[11px] text-orange-50">{{ language.t('أعد محاولة الدفع، أو غيّر طريقة الدفع، أو ألغِ الطلب', 'Retry payment, change the payment method, or cancel') }}</span></span>
                </a>
                <button type="button" (click)="chat()" [disabled]="busy()" class="flex min-h-14 w-full items-center gap-3 rounded-2xl bg-[#16834b] px-5 py-3 text-white shadow-lg shadow-emerald-900/15 transition hover:bg-[#116b3d] disabled:opacity-60">
                  <span class="text-xl" aria-hidden="true">💬</span>
                  <span class="text-start"><span class="block text-sm font-extrabold">{{ language.t('تواصل مع المطعم على واتساب', 'Chat with the restaurant on WhatsApp') }}</span><span class="block text-[11px] text-emerald-50">{{ language.t('نرسل تفاصيل طلبك ومشكلة الدفع تلقائياً', 'We include your order and the payment problem') }}</span></span>
                </button>
                @if (error()) { <p role="alert" class="text-center text-xs font-bold text-rose-600">{{ error() }}</p> }
              </div>
            </div>
          }
        }
      </div>
    </main>
  `
})
export class PaymentReturnComponent implements OnInit, OnDestroy {
  language = inject(LanguageService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private api = inject(ApiService);
  private whatsapp = inject(WhatsAppService);
  private customerAuth = inject(CustomerAuthService);
  private recent = inject(RecentOrdersService);

  view = signal<View>('checking');
  order = signal<OrderTracking | null>(null);
  busy = signal(false);
  error = signal('');
  orderId = 0;
  token = '';
  private landedOnSuccess = false;
  private reason: PaymentIssue = 'cancelled';
  private timer?: ReturnType<typeof setTimeout>;
  private attempts = 0;

  currency = computed(() => this.language.isEnglish() ? 'AED' : 'درهم');

  ngOnInit() {
    const query = this.route.snapshot.queryParamMap;
    this.orderId = Number(query.get('orderId'));
    this.token = query.get('t') || this.recent.orders().find(item => item.orderId === this.orderId)?.token || '';
    this.landedOnSuccess = this.router.url.startsWith('/payment/success');
    const reason = query.get('reason');
    if (reason === 'session_error' || reason === 'failed' || reason === 'expired') this.reason = reason;
    if (!(this.orderId > 0) || !this.token) { this.view.set('missing'); return; }
    this.customerAuth.init().subscribe();
    this.startChecking();
  }

  ngOnDestroy() { clearTimeout(this.timer); }

  startChecking() {
    this.attempts = 0;
    this.view.set('checking');
    this.check();
  }

  private check() {
    // On the success page, ask the API to confirm with Stripe directly instead of only waiting for the webhook.
    // Errors are ignored: tracking below still shows whatever the server knows.
    const sync$ = this.landedOnSuccess
      ? this.api.syncCardPayment(this.orderId, this.token).pipe(catchError(() => of(null)))
      : of(null);
    sync$.pipe(switchMap(() => this.api.trackOrder(this.orderId, this.token))).subscribe({
      next: order => {
        this.order.set(order);
        if (order.amountPaid > 0 && order.paymentStatus === 'Paid') {
          this.view.set(order.whatsAppConfirmedAt ? 'confirmed' : 'paid');
          return;
        }
        if (order.paymentStatus === 'Expired') this.reason = 'expired';
        // The webhook can arrive a few seconds after the customer is sent back: keep checking on the success page.
        if (this.landedOnSuccess && order.paymentStatus === 'AwaitingPayment' && this.reason === 'cancelled') {
          if (++this.attempts >= 20) { this.view.set('slow'); return; }
          this.timer = setTimeout(() => this.check(), 2500);
          return;
        }
        this.view.set('failed');
      },
      error: error => {
        if (error?.status === 404) { this.view.set('missing'); return; }
        if (++this.attempts >= 5) { this.view.set('slow'); return; }
        this.timer = setTimeout(() => this.check(), 3000);
      }
    });
  }

  /** My Orders detail when signed in; otherwise the public order page (which has the same actions). */
  ordersLink(): unknown[] { return this.customerAuth.isSignedIn() ? ['/account/orders', this.orderId] : ['/order', this.orderId]; }
  ordersQuery(): Record<string, string> | null { return this.customerAuth.isSignedIn() ? null : { t: this.token }; }

  issueText(): string {
    switch (this.reason) {
      case 'session_error': return this.language.t('تعذر فتح صفحة الدفع.', 'The payment page could not be opened.');
      case 'expired': return this.language.t('انتهت مهلة الدفع.', 'The payment time ran out.');
      case 'failed': return this.language.t('فشلت عملية الدفع.', 'The payment failed.');
      default: return this.language.t('تم إلغاء صفحة الدفع أو إغلاقها.', 'The payment page was cancelled or closed.');
    }
  }

  confirm() {
    this.busy.set(true);
    this.error.set('');
    this.whatsapp.confirmOrder(this.orderId, this.token).subscribe({
      error: err => { this.busy.set(false); this.error.set(this.language.isEnglish() ? 'Could not open WhatsApp. Please try again.' : (err?.error?.message || 'تعذر فتح واتساب. حاول مرة أخرى.')); }
    });
  }

  chat() {
    this.busy.set(true);
    this.error.set('');
    this.whatsapp.reportPaymentIssue(this.orderId, this.token, this.reason).subscribe({
      error: () => { this.busy.set(false); this.error.set(this.language.t('تعذر فتح واتساب. حاول مرة أخرى.', 'Could not open WhatsApp. Please try again.')); }
    });
  }
}
