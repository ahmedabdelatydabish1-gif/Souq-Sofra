import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterModule } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { ApiService } from '../../../core/services/api.service';
import { CartService } from '../../../core/services/cart.service';
import { CheckoutPrefillService, CustomerOrdersService } from '../../../core/services/customer-orders.service';
import { LanguageService } from '../../../core/services/language.service';
import { NotificationService } from '../../../core/services/notification.service';
import { RecentOrdersService } from '../../../core/services/recent-orders.service';
import { ReorderPreview, ReorderPreviewItem } from '../../../core/models/models';
import { money, paymentMethodLabel } from '../order-labels';

/**
 * "Order again": shows the past order re-checked against the live menu (availability + current prices),
 * lets the customer adjust quantities or drop items, then either places it with the same details or
 * moves everything into the regular checkout to edit. Prices shown here are for review only; the API
 * prices the new order again when it is placed.
 */
@Component({
  selector: 'app-reorder-review',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <section [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="min-h-screen bg-[radial-gradient(ellipse_at_top,_#fff4e8_0%,_#fffaf5_42%,_#f8f7f4_100%)] px-4 py-8 sm:px-6 sm:py-12">
      <div class="mx-auto max-w-6xl">
        <a [routerLink]="['/account/orders', orderId]" class="mb-5 inline-flex items-center gap-2 text-sm font-bold text-primaryDark hover:text-primary">
          <span aria-hidden="true">{{ language.isEnglish() ? '←' : '→' }}</span>{{ language.t('تفاصيل الطلب', 'Order details') }}
        </a>

        @if (loadError()) {
          <div role="alert" class="rounded-2xl border border-rose-100 bg-rose-50 p-6 text-sm text-rose-700">
            {{ loadError() }}
            <button type="button" (click)="load()" class="ms-2 font-bold underline">{{ language.t('إعادة المحاولة', 'Try again') }}</button>
          </div>
        } @else if (!preview()) {
          <div class="grid gap-6 lg:grid-cols-12">
            <div class="h-80 animate-pulse rounded-[2rem] bg-white/70 lg:col-span-7"></div>
            <div class="h-80 animate-pulse rounded-[2rem] bg-white/70 lg:col-span-5"></div>
          </div>
        } @else {
          @let p = preview()!;
          <header class="mb-6">
            <h1 class="font-baloo text-3xl font-black tracking-tight text-primaryDark sm:text-4xl">{{ language.t('اطلب مرة أخرى', 'Order again') }}</h1>
            <p class="mt-2 text-sm text-gray-600">{{ language.t('راجعنا طلبك رقم', 'We re-checked order') }} #{{ p.sourceOrderNumber }} {{ language.t('مع المنيو والأسعار الحالية.', 'against today’s menu and prices.') }}</p>
          </header>

          <!-- Change summary -->
          @if (p.hasUnavailableItems || p.hasOptionChanges || p.hasPriceChanges) {
            <div role="status" class="mb-6 space-y-1.5 rounded-2xl border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
              <p class="font-extrabold">{{ language.t('تغييرات منذ طلبك السابق', 'Changes since your last order') }}</p>
              @if (p.hasUnavailableItems) { <p>• {{ language.t('بعض الأصناف غير متاحة حالياً وسيتم تخطيها.', 'Some items are unavailable right now and will be skipped.') }}</p> }
              @if (p.hasOptionChanges) { <p>• {{ language.t('بعض الإضافات لم تعد متاحة وتم حذفها من الصنف.', 'Some extras are no longer available and were removed.') }}</p> }
              @if (p.hasPriceChanges) { <p>• {{ language.t('تغيرت بعض الأسعار؛ الإجمالي أدناه محسوب بالأسعار الحالية.', 'Some prices changed; the total below uses current prices.') }}</p> }
            </div>
          } @else {
            <div role="status" class="mb-6 rounded-2xl border border-emerald-200 bg-emerald-50 p-4 text-sm font-bold text-emerald-800">✓ {{ language.t('كل الأصناف متاحة بنفس الأسعار.', 'Everything is available at the same prices.') }}</div>
          }

          <div class="grid grid-cols-1 items-start gap-6 lg:grid-cols-12 lg:gap-8">
            <!-- Items -->
            <div class="space-y-3 lg:col-span-7">
              @for (item of p.items; track item.orderItemId) {
                @let unavailable = item.status === 'unavailable';
                @let removed = isRemoved(item);
                <article class="rounded-[1.6rem] border bg-white p-4 transition sm:p-5"
                  [class.border-orange-100]="!unavailable && !removed" [class.border-rose-200]="unavailable" [class.opacity-60]="unavailable || removed">
                  <div class="flex gap-4">
                    <div class="h-20 w-20 shrink-0 overflow-hidden rounded-2xl bg-orange-50" [class.grayscale]="unavailable">
                      <img [src]="imageUrl(item.imageUrl)" alt="" class="h-full w-full object-cover">
                    </div>
                    <div class="min-w-0 flex-1">
                      <div class="flex flex-wrap items-start justify-between gap-2">
                        <div class="min-w-0">
                          <h2 class="font-baloo text-lg font-extrabold leading-snug text-primaryDark" [class.line-through]="unavailable">{{ name(item) }}</h2>
                          @if (item.variantNameAr) { <p class="text-xs text-gray-500">{{ language.t('الخيار:', 'Option:') }} {{ language.isEnglish() ? (item.variantNameEn || item.variantNameAr) : item.variantNameAr }}</p> }
                        </div>
                        <span class="rounded-full px-2.5 py-1 text-[10px] font-extrabold ring-1" [ngClass]="badgeTone(item)">{{ badge(item) }}</span>
                      </div>
                      @if (item.addons.length) {
                        <p class="mt-1 text-xs text-gray-500">{{ language.t('إضافات:', 'Extras:') }}
                          @for (addon of item.addons; track addon.addonId; let last = $last) {
                            <span [class.line-through]="!addon.available" [class.text-rose-600]="!addon.available">{{ language.isEnglish() ? (addon.nameEn || addon.nameAr) : addon.nameAr }}</span>{{ last ? '' : (language.isEnglish() ? ', ' : '، ') }}
                          }
                        </p>
                      }
                      @if (unavailable) {
                        <p class="mt-2 text-xs font-bold text-rose-700">{{ item.reason === 'variant_unavailable' ? language.t('هذا الحجم لم يعد متاحاً. يمكنك اختياره من جديد من المنيو.', 'This size is no longer offered. You can pick it again from the menu.') : language.t('غير متاح حالياً، سيتم تخطيه.', 'Currently unavailable; it will be skipped.') }}</p>
                      } @else {
                        <div class="mt-3 flex flex-wrap items-center justify-between gap-3 border-t border-dashed border-orange-100 pt-3">
                          <div class="flex items-center gap-2">
                            @if (!removed) {
                              <div class="inline-flex items-center gap-1 rounded-xl border border-gray-200 bg-gray-50 p-1">
                                <button type="button" (click)="changeQty(item, -1)" [attr.aria-label]="language.t('تقليل الكمية', 'Decrease quantity')" class="flex h-8 w-8 items-center justify-center rounded-lg bg-white text-lg font-bold text-gray-600 shadow-sm hover:text-primary">−</button>
                                <span class="min-w-8 text-center text-sm font-extrabold text-primaryDark">{{ qty(item) }}</span>
                                <button type="button" (click)="changeQty(item, 1)" [attr.aria-label]="language.t('زيادة الكمية', 'Increase quantity')" class="flex h-8 w-8 items-center justify-center rounded-lg bg-primary text-lg font-bold text-white shadow-sm hover:bg-primaryDark">+</button>
                              </div>
                            }
                            <button type="button" (click)="toggleRemoved(item)" class="rounded-lg px-2 py-1 text-xs font-bold" [class.text-rose-600]="!removed" [class.text-primary]="removed">{{ removed ? language.t('إرجاع', 'Restore') : language.t('حذف', 'Remove') }}</button>
                          </div>
                          <div class="text-end">
                            @if (item.currentUnitPrice !== item.originalUnitPrice) {
                              <p class="text-[11px] text-gray-400"><span class="line-through">{{ money(item.originalUnitPrice) }}</span> → <span class="font-bold" [class.text-rose-600]="item.currentUnitPrice! > item.originalUnitPrice" [class.text-emerald-700]="item.currentUnitPrice! < item.originalUnitPrice">{{ money(item.currentUnitPrice) }}</span> {{ language.t('للقطعة', 'each') }}</p>
                            }
                            <p class="text-base font-black text-primaryDark">{{ money(removed ? 0 : item.currentUnitPrice! * qty(item)) }}</p>
                          </div>
                        </div>
                      }
                    </div>
                  </div>
                </article>
              }
            </div>

            <!-- Summary & details -->
            <aside class="overflow-hidden rounded-[1.8rem] border border-orange-100 bg-white shadow-[0_28px_72px_-38px_rgba(104,55,18,.52)] lg:sticky lg:top-24 lg:col-span-5">
              <div class="bg-gradient-to-br from-[#9f3f0d] via-[#b94c10] to-[#d26015] px-5 py-5 text-white sm:px-6">
                <p class="text-xs font-semibold text-orange-100">{{ language.t('بنفس بيانات طلبك السابق', 'Using your previous details') }}</p>
                <h2 class="mt-0.5 font-baloo text-2xl font-black">{{ language.t('ملخص الطلب', 'Order summary') }}</h2>
              </div>
              <div class="space-y-5 p-5 sm:p-6">
                <div class="space-y-2 rounded-2xl bg-[#fffaf5] p-4 text-sm">
                  <div class="flex justify-between text-gray-600"><span>{{ language.t('المجموع الفرعي', 'Subtotal') }}</span><span class="font-bold text-gray-900">{{ money(subTotal()) }}</span></div>
                  <div class="flex justify-between text-gray-600"><span>{{ language.t('رسوم التوصيل', 'Delivery fee') }}</span>
                    <span class="font-bold text-gray-900">
                      @if (p.delivery.currentFee !== p.delivery.originalFee) { <span class="me-1 text-xs font-normal text-gray-400 line-through">{{ money(p.delivery.originalFee) }}</span> }
                      {{ money(p.delivery.currentFee) }}
                    </span>
                  </div>
                  <div class="border-t border-dashed border-orange-200 pt-2"></div>
                  <div class="flex items-end justify-between"><span class="font-extrabold text-primaryDark">{{ language.t('الإجمالي الجديد', 'New total') }}</span><span class="text-2xl font-black text-primaryDark">{{ money(total()) }}</span></div>
                  <p class="text-end text-[11px] text-gray-400">{{ language.t('الإجمالي السابق:', 'Previous total:') }} {{ money(p.totals.originalTotal) }} · {{ language.t('شامل الضريبة', 'VAT included') }}</p>
                </div>

                <dl class="space-y-3 text-sm">
                  <div class="flex items-start gap-3"><span class="mt-0.5" aria-hidden="true">👤</span><div><dt class="text-xs font-bold text-gray-500">{{ language.t('التواصل', 'Contact') }}</dt><dd class="text-gray-800">{{ p.contact.name }} · <span dir="ltr">{{ p.contact.phone }}</span></dd>@if (p.contact.email) { <dd class="text-xs text-gray-500" dir="ltr">{{ p.contact.email }}</dd> }</div></div>
                  <div class="flex items-start gap-3"><span class="mt-0.5" aria-hidden="true">{{ p.delivery.type === 'pickup' ? '🏪' : '📍' }}</span><div class="min-w-0"><dt class="text-xs font-bold text-gray-500">{{ p.delivery.type === 'pickup' ? language.t('استلام من الفرع', 'Branch pickup') : language.t('التوصيل إلى', 'Deliver to') }}</dt>
                    @if (p.delivery.type === 'delivery') { <dd class="break-words text-gray-800">{{ p.delivery.displayAddress }}</dd> }
                    @if (!p.delivery.ready) { <dd class="mt-1 text-xs font-bold text-rose-700">{{ p.delivery.zoneAvailable ? language.t('نحتاج تحديد موقعك على الخريطة من جديد.', 'Please pin your location on the map again.') : language.t('التوصيل لهذه المنطقة غير متاح حالياً.', 'Delivery to this area is not available right now.') }}</dd> }
                  </div></div>
                  <div class="flex items-start gap-3"><span class="mt-0.5" aria-hidden="true">💳</span><div><dt class="text-xs font-bold text-gray-500">{{ language.t('طريقة الدفع', 'Payment method') }}</dt><dd class="text-gray-800">{{ methodLabel(p.paymentMethod) }}</dd>
                    @if (!p.paymentMethodAvailable) { <dd class="mt-1 text-xs font-bold text-rose-700">{{ language.t('طريقة الدفع هذه غير متاحة لهذا الطلب. اختر طريقة أخرى.', 'This payment method is not available for this order. Please choose another.') }}</dd> }
                  </div></div>
                  @if (p.notes) { <div class="flex items-start gap-3"><span class="mt-0.5" aria-hidden="true">📝</span><div class="min-w-0"><dt class="text-xs font-bold text-gray-500">{{ language.t('ملاحظات', 'Notes') }}</dt><dd class="break-words text-gray-800">{{ p.notes }}</dd></div></div> }
                </dl>

                @if (submitError()) { <p role="alert" class="rounded-xl border border-rose-100 bg-rose-50 p-3 text-xs text-rose-700">{{ submitError() }}</p> }

                <div class="grid gap-2">
                  <button type="button" (click)="confirm()" [disabled]="!canConfirm() || submitting()"
                    class="flex min-h-12 w-full items-center justify-center gap-2 rounded-2xl bg-[#16834b] px-5 py-3.5 text-sm font-extrabold text-white shadow-lg shadow-emerald-900/15 transition hover:bg-[#116b3d] disabled:cursor-not-allowed disabled:opacity-50">
                    {{ submitting() ? language.t('جارٍ إرسال الطلب…', 'Placing your order…') : hasChanges() ? language.t('موافق على التغييرات وتأكيد الطلب', 'Accept changes & place order') : language.t('تأكيد الطلب بنفس البيانات', 'Place order with same details') }}
                  </button>
                  <button type="button" (click)="editInCheckout()" [disabled]="submitting() || !keptItems().length"
                    class="flex min-h-11 w-full items-center justify-center rounded-2xl bg-white px-5 py-2.5 text-sm font-extrabold text-primaryDark ring-1 ring-orange-200 transition hover:bg-orange-50 disabled:opacity-50">
                    ✎ {{ language.t('تعديل البيانات قبل الطلب', 'Edit details before ordering') }}
                  </button>
                  @if (!canConfirm() && keptItems().length) {
                    <p class="text-center text-[11px] text-gray-500">{{ language.t('اضغط «تعديل البيانات» لإكمال المعلومات الناقصة.', 'Use “Edit details” to complete the missing information.') }}</p>
                  }
                  @if (!keptItems().length) {
                    <p class="text-center text-[11px] text-rose-600">{{ language.t('لا توجد أصناف متاحة للطلب.', 'There are no available items to order.') }} <a routerLink="/menu" class="font-bold underline">{{ language.t('تصفح المنيو', 'Browse the menu') }}</a></p>
                  }
                </div>
                <p class="text-center text-[11px] leading-5 text-gray-500">
                  {{ language.t('بتأكيد الطلب فإنك توافق على', 'By placing an order you agree to the') }}
                  <a routerLink="/policies/terms" class="font-bold text-[#16834b] underline">{{ language.t('الشروط والأحكام', 'Terms & conditions') }}</a>.
                </p>
              </div>
            </aside>
          </div>
        }
      </div>
    </section>
  `
})
export class ReorderReviewComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private ordersApi = inject(CustomerOrdersService);
  private api = inject(ApiService);
  private cart = inject(CartService);
  private prefill = inject(CheckoutPrefillService);
  private notifications = inject(NotificationService);
  private recentOrders = inject(RecentOrdersService);
  language = inject(LanguageService);

  orderId = 0;
  preview = signal<ReorderPreview | null>(null);
  loadError = signal('');
  submitting = signal(false);
  submitError = signal('');
  private quantities = signal<Record<number, number>>({});
  private removed = signal<Set<number>>(new Set());
  private idempotencyKey = '';

  /** Items that will be ordered: available and not removed by the customer. */
  keptItems = computed(() => (this.preview()?.items ?? []).filter(item => item.status !== 'unavailable' && !this.removed().has(item.orderItemId)));
  subTotal = computed(() => this.keptItems().reduce((sum, item) => sum + (item.currentUnitPrice ?? 0) * this.qty(item), 0));
  total = computed(() => this.subTotal() + (this.preview()?.delivery.currentFee ?? 0));
  hasChanges = computed(() => { const p = this.preview(); return !!p && (p.hasUnavailableItems || p.hasOptionChanges || p.hasPriceChanges); });
  canConfirm = computed(() => { const p = this.preview(); return !!p && p.delivery.ready && p.paymentMethodAvailable && this.keptItems().length > 0; });

  ngOnInit() {
    this.orderId = Number(this.route.snapshot.paramMap.get('id'));
    this.load();
  }

  load() {
    this.loadError.set('');
    this.preview.set(null);
    this.ordersApi.reorderPreview(this.orderId).subscribe({
      next: preview => {
        this.quantities.set(Object.fromEntries(preview.items.map(item => [item.orderItemId, item.quantity])));
        this.removed.set(new Set());
        this.preview.set(preview);
      },
      error: error => this.loadError.set(error?.status === 404
        ? this.language.t('الطلب غير موجود.', 'Order not found.')
        : error?.status === 409
          ? this.language.t('يمكن إعادة الطلب بعد اكتماله فقط.', 'You can reorder once the order is completed.')
          : this.language.t('تعذر التحقق من الطلب الآن.', 'Could not check the order right now.'))
    });
  }

  qty(item: ReorderPreviewItem) { return this.quantities()[item.orderItemId] ?? item.quantity; }
  isRemoved(item: ReorderPreviewItem) { return this.removed().has(item.orderItemId); }

  changeQty(item: ReorderPreviewItem, delta: number) {
    const next = Math.min(99, this.qty(item) + delta);
    if (next < 1) { this.toggleRemoved(item); return; }
    this.quantities.update(map => ({ ...map, [item.orderItemId]: next }));
  }

  toggleRemoved(item: ReorderPreviewItem) {
    this.removed.update(set => {
      const next = new Set(set);
      if (next.has(item.orderItemId)) next.delete(item.orderItemId); else next.add(item.orderItemId);
      return next;
    });
  }

  /** Places the order with the original details. The API re-validates and re-prices every item. */
  confirm() {
    const p = this.preview();
    if (!p || !this.canConfirm() || this.submitting()) return;
    this.submitting.set(true);
    this.submitError.set('');
    this.idempotencyKey ||= crypto.randomUUID();
    const expectedTotal = this.total();

    this.api.createOrder({
      customerName: p.contact.name,
      customerPhone: p.contact.phone,
      customerEmail: p.contact.email || undefined,
      deliveryAddress: p.delivery.type === 'pickup' ? 'استلام من الفرع' : (p.delivery.addressDetails ?? ''),
      branchId: 1,
      deliveryType: p.delivery.type,
      deliveryZoneId: p.delivery.zoneId ?? undefined,
      deliveryLatitude: p.delivery.latitude ?? undefined,
      deliveryLongitude: p.delivery.longitude ?? undefined,
      paymentMethod: p.paymentMethod,
      notes: p.notes || undefined,
      orderChannel: p.paymentMethod === 'WhatsApp' ? 'WhatsApp' : 'Website',
      // unitPrice is informational only: the server ignores it and uses live prices.
      items: this.keptItems().map(item => ({
        productId: item.productId,
        variantId: item.variantId ?? undefined,
        quantity: this.qty(item),
        unitPrice: item.currentUnitPrice ?? 0,
        addonIds: item.availableAddonIds
      }))
    }, this.idempotencyKey).subscribe({
      next: order => {
        this.idempotencyKey = '';
        if (Math.abs(order.total - expectedTotal) > 0.009) {
          this.notifications.show(this.language.t(`تغيّر سعر أحد الأصناف أثناء الطلب. الإجمالي النهائي: ${order.total} درهم.`, `A price changed while ordering. Final total: ${order.total} AED.`), 'info');
        }
        if (!order.viewToken) { this.submitting.set(false); this.router.navigate(['/account/orders']); return; }
        this.recentOrders.add({ orderId: order.orderId, orderNumber: order.orderNumber, token: order.viewToken, createdAt: new Date().toISOString() });
        if (order.nextAction === 'redirect') {
          this.api.createCardSession(order.orderId, order.viewToken).subscribe({
            next: session => { window.location.href = session.url; },
            error: () => { this.submitting.set(false); this.router.navigate(['/payment/cancel'], { queryParams: { orderId: order.orderId, t: order.viewToken, reason: 'session_error' } }); }
          });
          return;
        }
        this.submitting.set(false);
        this.router.navigate(['/order', order.orderId], { queryParams: { t: order.viewToken } });
      },
      error: error => {
        this.submitting.set(false);
        this.submitError.set(this.language.isEnglish()
          ? 'The order could not be placed. Availability or prices may have just changed; we refreshed the review.'
          : (error?.error?.message || 'تعذر إرسال الطلب. ربما تغيّر توفر الأصناف أو أسعارها؛ تم تحديث المراجعة.'));
        // Something changed between the preview and the order: re-check with the live menu.
        if (error?.status === 400) this.load();
      }
    });
  }

  /** Moves the kept items into the cart and pre-fills checkout, so the customer can change anything. */
  async editInCheckout() {
    const p = this.preview();
    if (!p || !this.keptItems().length) return;
    if (this.cart.items().length) {
      const ok = await this.notifications.confirm(this.language.t('سيتم استبدال محتويات السلة الحالية بأصناف هذا الطلب. متابعة؟', 'Your current cart will be replaced with this order’s items. Continue?'));
      if (!ok) return;
    }
    this.submitting.set(true);
    try {
      const products = await firstValueFrom(this.api.getProducts());
      this.cart.clear();
      let added = 0;
      for (const item of this.keptItems()) {
        const product = products.find(candidate => candidate.productId === item.productId);
        if (!product) continue;
        const variant = item.variantId ? product.variants.find(v => v.variantId === item.variantId) : undefined;
        const addons = product.addons.filter(addon => addon.addonId != null && item.availableAddonIds.includes(addon.addonId));
        this.cart.addItem(product, variant, this.qty(item), undefined, addons);
        added++;
      }
      if (!added) throw new Error('nothing_added');
      this.prefill.set({
        customerName: p.contact.name,
        customerPhone: p.contact.phone,
        customerEmail: p.contact.email,
        deliveryType: p.delivery.type,
        deliveryZoneId: p.delivery.zoneAvailable ? p.delivery.zoneId : null,
        latitude: p.delivery.latitude,
        longitude: p.delivery.longitude,
        addressText: p.delivery.addressDetails,
        notes: p.notes,
        paymentMethod: p.paymentMethodAvailable ? p.paymentMethod : null
      });
      this.router.navigate(['/cart']);
    } catch {
      this.submitting.set(false);
      this.submitError.set(this.language.t('تعذر نقل الأصناف إلى السلة. حاول مرة أخرى.', 'Could not move the items to your cart. Please try again.'));
    }
  }

  name(item: ReorderPreviewItem) { return this.language.isEnglish() ? (item.nameEn || item.nameAr) : item.nameAr; }
  money(value: number | null | undefined) { return money(this.language, value); }
  methodLabel(method: string) { return paymentMethodLabel(this.language, method); }

  badge(item: ReorderPreviewItem): string {
    switch (item.status) {
      case 'unavailable': return this.language.t('غير متاح', 'Unavailable');
      case 'options_changed': return this.language.t('إضافات غير متاحة', 'Extras changed');
      case 'price_changed': return this.language.t('تغيّر السعر', 'Price changed');
      default: return this.language.t('متاح', 'Available');
    }
  }

  badgeTone(item: ReorderPreviewItem): string {
    switch (item.status) {
      case 'unavailable': return 'bg-rose-50 text-rose-700 ring-rose-200';
      case 'options_changed': case 'price_changed': return 'bg-amber-50 text-amber-800 ring-amber-200';
      default: return 'bg-emerald-50 text-emerald-700 ring-emerald-200';
    }
  }

  imageUrl(url?: string | null): string {
    if (!url) return 'assets/MAIN.jpg';
    if (/^https?:\/\//i.test(url) || url.startsWith('assets/')) return url;
    return `${environment.apiOrigin}${url.startsWith('/') ? url : `/${url}`}`;
  }
}
