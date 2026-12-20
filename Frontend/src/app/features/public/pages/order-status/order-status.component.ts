import { Component, computed, inject, OnDestroy, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterModule } from '@angular/router';
import { ApiService } from '../../../../core/services/api.service';
import { LanguageService } from '../../../../core/services/language.service';
import { RecentOrdersService } from '../../../../core/services/recent-orders.service';
import { OrderTracking } from '../../../../core/models/models';
import { WhatsAppService } from '../../../../core/services/whatsapp.service';

type Tone = 'info' | 'success' | 'warning' | 'danger';

/** Customer order status page: /order/:id?t=<viewToken>. */
@Component({
  selector: 'app-order-status',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <main [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="mx-auto max-w-3xl px-4 py-8 font-cairo sm:px-6 sm:py-12">
      @if (loading()) {
        <div class="rounded-3xl border border-orange-100 bg-white p-10 text-center text-sm text-gray-500 shadow-sm">{{ language.t('جارٍ تحميل الطلب…', 'Loading your order…') }}</div>
      } @else if (notFound()) {
        <div class="rounded-3xl border border-rose-100 bg-white p-8 text-center shadow-sm">
          <p class="text-lg font-bold text-gray-900">{{ language.t('لم نجد هذا الطلب', 'We could not find this order') }}</p>
          <p class="mt-2 text-sm text-gray-500">{{ language.t('تأكد من فتح الرابط الكامل الذي ظهر بعد إرسال الطلب.', 'Make sure you opened the full link shown after placing the order.') }}</p>
          <a routerLink="/menu" class="mt-5 inline-flex rounded-xl bg-[#f58229] px-5 py-2.5 text-sm font-bold text-white">{{ language.t('العودة إلى المنيو', 'Back to the menu') }}</a>
        </div>
      } @else {
      @if (order(); as o) {
        <header class="rounded-[2rem] bg-gradient-to-br from-orange-600 via-orange-500 to-amber-400 px-6 py-8 text-white shadow-xl sm:px-10">
          <p class="text-xs font-bold text-white/80">{{ language.t('رقم الطلب', 'Order number') }}</p>
          <h1 class="font-baloo text-4xl font-black">#{{ o.orderNumber }}</h1>
          <p class="mt-1 text-xs text-white/80">{{ o.createdAt | date:'d MMM y, h:mm a' }}</p>
        </header>

        <!-- Current state + next action -->
        <section class="mt-6 rounded-[1.75rem] border bg-white p-6 shadow-sm" [ngClass]="toneBorder()">
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex h-10 w-10 shrink-0 items-center justify-center rounded-2xl text-xl" [ngClass]="toneBg()" aria-hidden="true">{{ state().icon }}</span>
            <div class="min-w-0">
              <h2 class="text-lg font-black text-gray-900">{{ state().title }}</h2>
              <p class="mt-1 text-sm leading-6 text-gray-600">{{ state().body }}</p>
              @if (remaining(); as r) {
                <p class="mt-2 inline-flex rounded-full bg-amber-50 px-3 py-1 text-xs font-bold text-amber-800" role="timer">⏱ {{ language.t('الوقت المتبقي للدفع', 'Time left to pay') }}: <span dir="ltr" class="ms-1">{{ r }}</span></p>
              }
            </div>
          </div>

          @if (showPayNow()) {
            <button type="button" (click)="payByCard()" [disabled]="openingCard()" class="mt-5 flex min-h-12 w-full items-center justify-center gap-2 rounded-2xl bg-[#f58229] px-5 py-3 text-sm font-extrabold text-white shadow-lg transition hover:bg-[#e06f17] disabled:opacity-60">
              <span aria-hidden="true">💳</span>{{ openingCard() ? language.t('جارٍ فتح صفحة الدفع…', 'Opening the payment page…') : o.paymentStatus === 'Failed' ? language.t('إعادة محاولة الدفع', 'Try paying again') : language.t('ادفع الآن', 'Pay now') }}
            </button>
            @if (cardError()) { <p class="mt-2 text-center text-xs font-bold text-rose-600">{{ cardError() }}</p> }
            <button type="button" (click)="chatAboutPayment()" [disabled]="openingWhatsApp()" class="mt-3 flex min-h-11 w-full items-center justify-center gap-2 rounded-2xl border border-emerald-200 bg-white px-5 py-2.5 text-sm font-extrabold text-[#16834b] transition hover:bg-emerald-50 disabled:opacity-60">
              <span aria-hidden="true">💬</span>{{ language.t('مشكلة في الدفع؟ تواصل مع المطعم', 'Payment problem? Chat with the restaurant') }}
            </button>
            <p class="mt-2 text-center text-[11px] text-gray-500">{{ language.t('الدفع على صفحة آمنة لمزود الدفع. لا نستلم بيانات بطاقتك.', 'You pay on the payment provider\'s secure page. We never see your card details.') }}</p>
          }

          @if (o.amountPaid > 0) {
            <a [routerLink]="['/order', o.orderId, 'receipt']" [queryParams]="{ t: token }" class="mt-5 flex min-h-11 w-full items-center justify-center gap-2 rounded-2xl border border-orange-200 bg-white px-5 py-2.5 text-sm font-extrabold text-orange-800 hover:bg-orange-50">
              🧾 {{ language.t('الفاتورة الضريبية', 'Tax invoice') }}
            </a>
          }

          @if (showWhatsAppButton()) {
            <button type="button" (click)="openWhatsApp()" [disabled]="openingWhatsApp()" class="mt-5 flex min-h-12 w-full items-center justify-center gap-2 rounded-2xl bg-[#16834b] px-5 py-3 text-sm font-extrabold text-white shadow-lg transition hover:bg-[#116b3d] disabled:opacity-60">
              <span aria-hidden="true">💬</span>{{ o.paymentMethod === 'WhatsApp' ? language.t('أرسل الطلب على واتساب لإتمام الدفع', 'Send the order on WhatsApp to pay') : language.t('تأكيد الطلب عبر واتساب', 'Confirm Order via WhatsApp') }}
            </button>
            @if (whatsAppError()) { <p role="alert" class="mt-2 text-center text-xs font-bold text-rose-600">{{ whatsAppError() }}</p> }
            @if (o.paymentMethod === 'WhatsApp') {
              <p class="mt-2 text-center text-[11px] text-gray-500">{{ language.t('لن نطلب منك أبداً بيانات بطاقتك عبر واتساب.', 'We will never ask for your card details on WhatsApp.') }}</p>
            }
          }
        </section>

        <!-- Progress -->
        <ol class="mt-6 grid grid-cols-2 gap-2 sm:grid-cols-4" [attr.aria-label]="language.t('مراحل الطلب', 'Order progress')">
          @for (step of steps(); track step.key) {
            <li class="rounded-2xl border px-3 py-3 text-center text-xs font-bold"
                [ngClass]="step.done ? 'border-emerald-200 bg-emerald-50 text-emerald-800' : step.current ? 'border-orange-300 bg-orange-50 text-orange-800' : 'border-gray-100 bg-white text-gray-400'">
              <span class="block text-base" aria-hidden="true">{{ step.done ? '✓' : step.current ? '●' : '○' }}</span>{{ step.label }}
            </li>
          }
        </ol>

        <!-- Summary -->
        <section class="mt-6 rounded-[1.75rem] border border-orange-100 bg-white p-6 shadow-sm">
          <h2 class="mb-3 font-baloo text-lg font-bold text-gray-900">{{ language.t('تفاصيل الطلب', 'Order details') }}</h2>
          <ul class="divide-y divide-gray-100 text-sm">
            @for (item of o.items; track $index) {
              <li class="flex justify-between gap-3 py-2">
                <span>
                  {{ language.isEnglish() ? (item.productNameEn || item.productNameAr) : item.productNameAr }}
                  @if (item.variantNameAr) { <span class="text-gray-500">- {{ language.isEnglish() ? (item.variantNameEn || item.variantNameAr) : item.variantNameAr }}</span> }
                  × {{ item.quantity }}
                  @if (item.addons.length) { <span class="block text-[11px] text-gray-500">+ {{ addonNames(item.addons) }}</span> }
                </span>
                <span class="shrink-0 font-bold">{{ item.totalPrice }} {{ currency() }}</span>
              </li>
            }
          </ul>
          <dl class="mt-3 space-y-1 border-t border-gray-100 pt-3 text-sm">
            <div class="flex justify-between"><dt class="text-gray-500">{{ language.t('المجموع الفرعي', 'Subtotal') }}</dt><dd>{{ o.subTotal }} {{ currency() }}</dd></div>
            <div class="flex justify-between"><dt class="text-gray-500">{{ language.t('رسوم التوصيل', 'Delivery fee') }}</dt><dd>{{ o.deliveryFee }} {{ currency() }}</dd></div>
            @if (o.vatAmount > 0) { <div class="flex justify-between text-xs"><dt class="text-gray-400">{{ language.t('منها ضريبة القيمة المضافة', 'Includes VAT') }}</dt><dd class="text-gray-400">{{ o.vatAmount }} {{ currency() }}</dd></div> }
            <div class="flex justify-between text-base font-black"><dt>{{ language.t('الإجمالي', 'Total') }}</dt><dd>{{ o.totalAmount }} {{ currency() }}</dd></div>
            @if (o.amountRefunded > 0) { <div class="flex justify-between text-emerald-700"><dt>{{ language.t('تم استرداد', 'Refunded') }}</dt><dd>{{ o.amountRefunded }} {{ currency() }}</dd></div> }
          </dl>
          <p class="mt-4 rounded-xl bg-gray-50 p-3 text-xs text-gray-600"><strong>{{ language.t('طريقة الدفع', 'Payment method') }}:</strong> {{ methodLabel() }}</p>
          <p class="mt-2 rounded-xl bg-gray-50 p-3 text-xs text-gray-600"><strong>{{ language.t('العنوان', 'Address') }}:</strong> {{ o.deliveryAddress }}</p>
        </section>

        <p class="mt-6 text-center text-xs text-gray-500">
          {{ language.t('احتفظ بهذا الرابط لمتابعة طلبك.', 'Keep this link to follow your order.') }}
          <a routerLink="/policies/refund" class="font-bold underline">{{ language.t('سياسة الاسترجاع', 'Refund policy') }}</a>
        </p>
      }
      }
    </main>
  `
})
export class OrderStatusComponent implements OnInit, OnDestroy {
  language = inject(LanguageService);
  private api = inject(ApiService);
  private route = inject(ActivatedRoute);
  private recent = inject(RecentOrdersService);

  order = signal<OrderTracking | null>(null);
  loading = signal(true);
  notFound = signal(false);
  openingWhatsApp = signal(false);
  whatsAppError = signal('');
  private whatsapp = inject(WhatsAppService);
  openingCard = signal(false);
  cardError = signal('');
  private now = signal(Date.now());
  /** Server clock minus browser clock, so the countdown does not depend on the device time. */
  private clockOffset = 0;
  private orderId = 0;
  token = '';
  private pollTimer?: ReturnType<typeof setTimeout>;
  private tickTimer?: ReturnType<typeof setInterval>;

  currency = computed(() => this.language.isEnglish() ? 'AED' : 'درهم');

  remaining = computed(() => {
    const o = this.order();
    if (!o?.paymentExpiresAt || o.paymentStatus !== 'AwaitingPayment') return null;
    const ms = new Date(o.paymentExpiresAt).getTime() - (this.now() + this.clockOffset);
    if (ms <= 0) return '00:00';
    const total = Math.floor(ms / 1000);
    const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60;
    const pad = (n: number) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
  });

  /** Card order paid online but not yet confirmed with the restaurant on WhatsApp. */
  paidAwaitingConfirmation = computed(() => {
    const o = this.order();
    return !!o && o.paymentMethod === 'Card' && o.paymentStatus === 'Paid' && o.orderStatus === 'Pending' && !o.whatsAppConfirmedAt;
  });

  /** Every payment method confirms on WhatsApp: Cash and paid Card once, WhatsApp payments until paid. */
  showWhatsAppButton = computed(() => {
    const o = this.order();
    if (!o || o.orderStatus !== 'Pending') return false;
    if (o.paymentMethod === 'WhatsApp') return o.paymentStatus === 'AwaitingPayment' || o.paymentStatus === 'Failed';
    if (o.paymentMethod === 'Cash') return o.paymentStatus === 'Pending' && !o.whatsAppConfirmedAt;
    return this.paidAwaitingConfirmation();
  });

  showPayNow = computed(() => {
    const o = this.order();
    return !!o && o.paymentMethod === 'Card' && (o.paymentStatus === 'AwaitingPayment' || o.paymentStatus === 'Failed');
  });

  payByCard() {
    const o = this.order();
    if (!o) return;
    this.openingCard.set(true);
    this.cardError.set('');
    this.api.createCardSession(o.orderId, this.token).subscribe({
      next: session => { window.location.href = session.url; },
      error: err => {
        this.openingCard.set(false);
        this.cardError.set(this.language.isEnglish() ? 'Could not open the payment page. Please try again.' : (err?.error?.message || 'تعذر فتح صفحة الدفع. حاول مرة أخرى.'));
        this.load();
      }
    });
  }

  methodLabel = computed(() => {
    const o = this.order();
    if (!o) return '';
    switch (o.paymentMethod) {
      case 'Card': return this.language.t('بطاقة (أونلاين)', 'Card (online)');
      case 'WhatsApp': return this.language.t('عبر واتساب', 'Via WhatsApp');
      default: return o.cashCollectionPoint === 'Branch' ? this.language.t('نقداً في الفرع', 'Cash at the branch') : this.language.t('نقداً للمندوب عند التوصيل', 'Cash to the driver');
    }
  });

  /** What the customer sees right now, and what they should do next. */
  state = computed((): { icon: string; title: string; body: string; tone: Tone } => {
    const o = this.order();
    const t = (ar: string, en: string) => this.language.t(ar, en);
    if (!o) return { icon: '', title: '', body: '', tone: 'info' };
    switch (o.paymentStatus) {
      case 'Expired': return { icon: '⌛', tone: 'danger', title: t('انتهت مهلة الدفع', 'Payment time ran out'), body: t('تم إلغاء الطلب لأنه لم يُدفع في الوقت المحدد. يمكنك إرسال طلب جديد.', 'The order was cancelled because it was not paid in time. You can place a new order.') };
      case 'Cancelled': return { icon: '✕', tone: 'danger', title: t('تم إلغاء الطلب', 'Order cancelled'), body: t('تواصل معنا إذا كان لديك أي استفسار.', 'Contact us if you have any questions.') };
      case 'Refunded': return { icon: '↩', tone: 'info', title: t('تم استرداد المبلغ', 'Refunded'), body: o.paymentMethod === 'Card' ? t('يظهر المبلغ في بطاقتك خلال 5 إلى 14 يوم عمل حسب البنك.', 'The amount appears on your card within 5–14 business days, depending on your bank.') : t('تم إرجاع المبلغ بالكامل.', 'The full amount has been returned.') };
      case 'Failed':
        return o.paymentMethod === 'WhatsApp'
          ? { icon: '!', tone: 'warning', title: t('لم يتم تأكيد الدفع', 'Payment not confirmed'), body: t('لم يتمكن المطعم من تأكيد الدفع. تواصل معنا على واتساب لإتمامه.', 'The restaurant could not confirm your payment. Contact us on WhatsApp to complete it.') }
          : { icon: '!', tone: 'warning', title: t('لم تتم عملية الدفع', 'Payment did not go through'), body: t('لم يتم خصم أي مبلغ. يمكنك المحاولة مرة أخرى.', 'You were not charged. You can try again.') };
      case 'AwaitingPayment':
        return o.paymentMethod === 'WhatsApp'
          ? { icon: '💬', tone: 'warning', title: t('بانتظار الدفع عبر واتساب', 'Waiting for payment on WhatsApp'), body: t('أرسل الطلب على واتساب وسيرسل لك المطعم طريقة الدفع. يبدأ التجهيز بعد تأكيد الدفع.', 'Send the order on WhatsApp and the restaurant will send you payment details. Preparation starts once payment is confirmed.') }
          : { icon: '💳', tone: 'warning', title: t('بانتظار الدفع بالبطاقة', 'Waiting for card payment'), body: t('أكمل الدفع في صفحة الدفع الآمنة. ستتحدث هذه الصفحة تلقائياً.', 'Complete payment on the secure payment page. This page updates automatically.') };
    }
    if (this.paidAwaitingConfirmation()) {
      return { icon: '!', tone: 'warning', title: t('تم الدفع بنجاح، لكن الطلب لم يتأكد بعد', 'Payment succeeded, but the order is not confirmed yet'), body: t('أكّد طلبك مع المطعم على واتساب حتى نبدأ التجهيز.', 'Confirm your order with the restaurant on WhatsApp so we can start preparing it.') };
    }
    if (o.paymentMethod === 'Cash' && o.paymentStatus === 'Pending' && o.orderStatus === 'Pending' && !o.whatsAppConfirmedAt) {
      return { icon: '💬', tone: 'warning', title: t('أكّد طلبك على واتساب', 'Confirm your order on WhatsApp'), body: o.cashCollectionPoint === 'Branch' ? t('دفع نقدي في المطعم عند الاستلام. أكّد الطلب مع المطعم على واتساب.', 'Cash payment at the restaurant on pickup. Confirm the order with the restaurant on WhatsApp.') : t('دفع نقدي عند التوصيل. أكّد الطلب مع المطعم على واتساب.', 'Cash on delivery. Confirm the order with the restaurant on WhatsApp.') };
    }
    // Paid / PartiallyRefunded / cash Pending: follow the kitchen.
    const paidNote = o.paymentMethod === 'Cash' && o.paymentStatus === 'Pending'
      ? (o.cashCollectionPoint === 'Branch' ? t(' الدفع نقداً عند الاستلام من الفرع.', ' Pay cash when you collect at the branch.') : t(' الدفع نقداً للمندوب عند التوصيل.', ' Pay the driver in cash on delivery.'))
      : '';
    switch (o.orderStatus) {
      case 'Preparing': return { icon: '👨‍🍳', tone: 'info', title: t('جارٍ تجهيز طلبك', 'Your order is being prepared'), body: t('نحضّر طلبك طازجاً الآن.', 'We are preparing your order fresh.') + paidNote };
      case 'OutForDelivery': return { icon: '🛵', tone: 'info', title: o.cashCollectionPoint === 'Branch' ? t('طلبك جاهز', 'Your order is ready') : t('طلبك في الطريق', 'Your order is on its way'), body: paidNote.trim() || t('شكراً لطلبك.', 'Thank you for your order.') };
      case 'Completed': return { icon: '✓', tone: 'success', title: t('تم تسليم الطلب', 'Order completed'), body: t('بالهناء والشفاء! شكراً لاختيارك سوق وسفرة.', 'Enjoy your meal! Thank you for choosing Souq & Sofra.') };
      case 'Cancelled': return { icon: '✕', tone: 'danger', title: t('تم إلغاء الطلب', 'Order cancelled'), body: t('تواصل معنا إذا كان لديك أي استفسار.', 'Contact us if you have any questions.') };
      default: return { icon: '✓', tone: 'success', title: o.paymentStatus === 'Paid' ? t('تم تأكيد الدفع', 'Payment confirmed') : t('تم استلام طلبك', 'We received your order'), body: t('سيبدأ المطعم تجهيز طلبك قريباً.', 'The restaurant will start preparing it shortly.') + paidNote };
    }
  });

  steps = computed(() => {
    const o = this.order();
    const t = (ar: string, en: string) => this.language.t(ar, en);
    if (!o) return [];
    const order = ['Pending', 'Preparing', 'OutForDelivery', 'Completed'];
    const kitchen = Math.max(0, order.indexOf(o.orderStatus));
    const paid = o.paymentStatus === 'Paid' || o.paymentStatus === 'PartiallyRefunded' || o.paymentStatus === 'Refunded';
    const paymentStepDone = paid || (o.paymentMethod === 'Cash' && kitchen > 0);
    return [
      { key: 'received', label: t('تم الاستلام', 'Received'), done: true, current: false },
      { key: 'payment', label: o.paymentMethod === 'Cash' ? t('الدفع عند الاستلام', 'Pay on arrival') : t('الدفع', 'Payment'), done: paymentStepDone, current: !paymentStepDone && o.paymentMethod !== 'Cash' },
      { key: 'preparing', label: t('التجهيز', 'Preparing'), done: kitchen > 1, current: kitchen === 1 },
      { key: 'done', label: o.cashCollectionPoint === 'Branch' ? t('جاهز / مُسلَّم', 'Ready / collected') : t('في الطريق / مُسلَّم', 'On the way / delivered'), done: kitchen === 3, current: kitchen === 2 }
    ];
  });

  toneBorder = computed(() => ({ info: 'border-orange-100', success: 'border-emerald-200', warning: 'border-amber-200', danger: 'border-rose-200' })[this.state().tone]);
  toneBg = computed(() => ({ info: 'bg-orange-50', success: 'bg-emerald-50', warning: 'bg-amber-50', danger: 'bg-rose-50' })[this.state().tone]);

  ngOnInit() {
    this.orderId = Number(this.route.snapshot.paramMap.get('id'));
    this.token = this.route.snapshot.queryParamMap.get('t')
      || this.recent.orders().find(item => item.orderId === this.orderId)?.token
      || '';
    if (!this.orderId || !this.token) { this.loading.set(false); this.notFound.set(true); return; }
    this.tickTimer = setInterval(() => this.now.set(Date.now()), 1000);
    // Card orders: re-check an open checkout with Stripe once, in case its webhook was lost. Harmless otherwise.
    this.api.syncCardPayment(this.orderId, this.token).subscribe({ next: () => this.load(), error: () => this.load() });
  }

  ngOnDestroy() {
    clearTimeout(this.pollTimer);
    clearInterval(this.tickTimer);
  }

  addonNames(addons: { nameAr: string; nameEn: string }[]): string {
    return addons.map(a => this.language.isEnglish() ? (a.nameEn || a.nameAr) : a.nameAr).join(this.language.isEnglish() ? ', ' : '، ');
  }

  openWhatsApp() {
    const o = this.order();
    if (!o) return;
    this.openingWhatsApp.set(true);
    this.whatsAppError.set('');
    this.whatsapp.confirmOrder(o.orderId, this.token).subscribe({
      next: () => this.openingWhatsApp.set(false),
      error: err => { this.openingWhatsApp.set(false); this.whatsAppError.set(this.language.isEnglish() ? 'Could not open WhatsApp. Please try again.' : (err?.error?.message || 'تعذر فتح واتساب. حاول مرة أخرى.')); }
    });
  }

  chatAboutPayment() {
    const o = this.order();
    if (!o) return;
    this.openingWhatsApp.set(true);
    this.whatsapp.reportPaymentIssue(o.orderId, this.token, o.paymentStatus === 'Failed' ? 'failed' : 'cancelled').subscribe({
      next: () => this.openingWhatsApp.set(false),
      error: () => this.openingWhatsApp.set(false)
    });
  }

  private load() {
    this.api.trackOrder(this.orderId, this.token).subscribe({
      next: order => {
        this.clockOffset = new Date(order.serverTime).getTime() - Date.now();
        this.order.set(order);
        this.loading.set(false);
        this.recent.add({ orderId: order.orderId, orderNumber: order.orderNumber, token: this.token, createdAt: order.createdAt });
        this.schedulePoll(order);
      },
      error: error => {
        this.loading.set(false);
        if (error?.status === 404) { this.notFound.set(true); return; }
        // Network hiccup: keep what we have and try again shortly.
        this.pollTimer = setTimeout(() => this.load(), 15000);
      }
    });
  }

  /** Poll fast while waiting for payment, slower while the kitchen works, stop when finished. */
  private schedulePoll(o: OrderTracking) {
    clearTimeout(this.pollTimer);
    const finished = ['Expired', 'Cancelled', 'Refunded'].includes(o.paymentStatus) || ['Completed', 'Cancelled'].includes(o.orderStatus);
    if (finished) return;
    const delay = o.paymentStatus === 'AwaitingPayment' ? 5000 : 20000;
    this.pollTimer = setTimeout(() => this.load(), delay);
  }
}
