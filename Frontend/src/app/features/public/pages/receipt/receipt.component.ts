import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterModule } from '@angular/router';
import { ApiService } from '../../../../core/services/api.service';
import { LanguageService } from '../../../../core/services/language.service';
import { RecentOrdersService } from '../../../../core/services/recent-orders.service';

/** VAT tax invoice and credit notes for a paid order: /order/:id/receipt?t=<viewToken>. Printable. */
@Component({
  selector: 'app-receipt',
  standalone: true,
  imports: [CommonModule, RouterModule],
  styles: [`@media print { .no-print { display: none !important; } main { padding: 0 !important; } .sheet { box-shadow: none !important; border: 0 !important; } }`],
  template: `
    <main [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="mx-auto max-w-3xl px-4 py-8 font-cairo text-sm text-gray-800">
      @if (error()) {
        <div class="rounded-3xl border border-rose-100 bg-white p-8 text-center shadow-sm">
          <p class="font-bold">{{ error() }}</p>
          <a [routerLink]="['/order', orderId]" [queryParams]="{ t: token }" class="mt-4 inline-block font-bold text-orange-700 underline">{{ language.t('العودة إلى الطلب', 'Back to the order') }}</a>
        </div>
      } @else if (r()) { @if (r(); as r) {
        <div class="no-print mb-4 flex justify-between gap-2">
          <a [routerLink]="['/order', orderId]" [queryParams]="{ t: token }" class="rounded-xl bg-gray-100 px-4 py-2 text-xs font-bold">← {{ language.t('الطلب', 'Order') }}</a>
          <button type="button" (click)="print()" class="rounded-xl bg-[#f58229] px-4 py-2 text-xs font-bold text-white">🖨 {{ language.t('طباعة / حفظ PDF', 'Print / save as PDF') }}</button>
        </div>

        <section class="sheet rounded-3xl border border-gray-100 bg-white p-6 shadow-sm sm:p-8">
          <header class="flex flex-wrap items-start justify-between gap-4 border-b border-gray-100 pb-4">
            <div>
              <h1 class="text-xl font-black">{{ r.seller.trn ? 'فاتورة ضريبية · Tax Invoice' : 'فاتورة · Invoice' }}</h1>
              <p class="mt-1 text-xs text-gray-500" dir="ltr">{{ r.invoiceNumber }} · {{ r.issuedAt | date:'d MMM y, h:mm a' }}</p>
              <p class="text-xs text-gray-500">{{ language.t('رقم الطلب', 'Order') }} #{{ r.orderNumber }}</p>
            </div>
            <div class="text-xs leading-5" [class.text-left]="language.isEnglish()">
              <p class="font-black">{{ r.seller.nameAr || 'سوق وسفرة' }}</p>
              <p class="font-bold" dir="ltr">{{ r.seller.nameEn || 'Souq & Sofra' }}</p>
              @if (r.seller.trn) { <p>TRN: <span dir="ltr">{{ r.seller.trn }}</span></p> }
              @if (r.seller.tradeLicense) { <p>{{ language.t('رخصة تجارية', 'Trade license') }}: <span dir="ltr">{{ r.seller.tradeLicense }}</span></p> }
              @if (r.seller.branch) { <p>{{ language.isEnglish() ? (r.seller.branch.addressEn || r.seller.branch.addressAr) : r.seller.branch.addressAr }}</p> }
              @if (r.seller.phone) { <p dir="ltr">{{ r.seller.phone }}</p> }
            </div>
          </header>

          <div class="mt-4 text-xs">
            <p class="font-bold text-gray-500">{{ language.t('العميل', 'Customer') }}</p>
            <p>{{ r.customer.customerName }} · <span dir="ltr">{{ r.customer.customerPhone }}</span></p>
            <p class="text-gray-500">{{ r.customer.deliveryAddress }}</p>
          </div>

          <table class="mt-5 w-full text-xs" [class.text-right]="!language.isEnglish()" [class.text-left]="language.isEnglish()">
            <thead class="bg-gray-50 text-gray-500"><tr>
              <th class="p-2">{{ language.t('الصنف', 'Item') }}</th><th class="p-2">{{ language.t('الكمية', 'Qty') }}</th><th class="p-2">{{ language.t('السعر', 'Price') }}</th><th class="p-2">{{ language.t('المجموع', 'Amount') }}</th>
            </tr></thead>
            <tbody class="divide-y divide-gray-100">
              @for (i of r.items; track $index) {
                <tr>
                  <td class="p-2">{{ language.isEnglish() ? (i.productNameEn || i.productNameAr) : i.productNameAr }}@if (i.variantNameAr) { <span class="text-gray-500"> - {{ language.isEnglish() ? (i.variantNameEn || i.variantNameAr) : i.variantNameAr }}</span> }
                    @if (i.addons.length) { <span class="block text-[10px] text-gray-500">+ {{ addonNames(i.addons) }}</span> }</td>
                  <td class="p-2">{{ i.quantity }}</td><td class="p-2">{{ money(i.unitPrice) }}</td><td class="p-2 font-bold">{{ money(i.totalPrice) }}</td>
                </tr>
              }
            </tbody>
          </table>

          <dl class="ms-auto mt-4 max-w-xs space-y-1 text-xs">
            <div class="flex justify-between"><dt>{{ language.t('المجموع الفرعي', 'Subtotal') }}</dt><dd>{{ money(r.subTotal) }}</dd></div>
            <div class="flex justify-between"><dt>{{ language.t('رسوم التوصيل', 'Delivery fee') }}</dt><dd>{{ money(r.deliveryFee) }}</dd></div>
            <div class="flex justify-between border-t border-gray-100 pt-1"><dt>{{ language.t('الإجمالي بدون الضريبة', 'Total excluding VAT') }}</dt><dd>{{ money(r.totalExclVat) }}</dd></div>
            <div class="flex justify-between"><dt>{{ language.t('ضريبة القيمة المضافة', 'VAT') }} {{ r.vatPercent }}%</dt><dd>{{ money(r.vatAmount) }}</dd></div>
            <div class="flex justify-between border-t border-gray-200 pt-1 text-sm font-black"><dt>{{ language.t('الإجمالي شامل الضريبة', 'Total including VAT') }}</dt><dd>{{ money(r.totalAmount) }}</dd></div>
            <div class="flex justify-between text-gray-500"><dt>{{ language.t('طريقة الدفع', 'Paid by') }}</dt><dd>{{ methodLabel(r.paymentMethod) }}</dd></div>
          </dl>

          @if (r.creditNotes.length) {
            <h2 class="mt-6 border-t border-gray-100 pt-4 text-sm font-black">{{ language.t('إشعارات دائنة', 'Credit notes') }} · Credit notes</h2>
            <table class="mt-2 w-full text-xs">
              <thead class="bg-gray-50 text-gray-500"><tr><th class="p-2">{{ language.t('الرقم', 'Number') }}</th><th class="p-2">{{ language.t('التاريخ', 'Date') }}</th><th class="p-2">{{ language.t('السبب', 'Reason') }}</th><th class="p-2">{{ language.t('الضريبة', 'VAT') }}</th><th class="p-2">{{ language.t('المبلغ', 'Amount') }}</th></tr></thead>
              <tbody class="divide-y divide-gray-100">
                @for (c of r.creditNotes; track c.number) {
                  <tr><td class="p-2" dir="ltr">{{ c.number }}</td><td class="p-2">{{ c.issuedAt | date:'d MMM y' }}</td><td class="p-2">{{ c.reason }}</td><td class="p-2">{{ money(c.vatAmount) }}</td><td class="p-2 font-bold">−{{ money(c.amount) }}</td></tr>
                }
              </tbody>
            </table>
          }
          <p class="mt-6 text-center text-[10px] text-gray-400">{{ language.t('الأسعار شاملة ضريبة القيمة المضافة.', 'Prices include VAT.') }} @if (r.seller.email) { · {{ r.seller.email }} }</p>
        </section>
      } } @else {
        <p class="py-16 text-center text-gray-500">{{ language.t('جارٍ تحميل الفاتورة…', 'Loading the invoice…') }}</p>
      }
    </main>
  `
})
export class ReceiptComponent implements OnInit {
  language = inject(LanguageService);
  private api = inject(ApiService);
  private route = inject(ActivatedRoute);
  private recent = inject(RecentOrdersService);

  r = signal<any>(null);
  error = signal('');
  orderId = 0;
  token = '';

  ngOnInit() {
    this.orderId = Number(this.route.snapshot.paramMap.get('id'));
    this.token = this.route.snapshot.queryParamMap.get('t') || this.recent.orders().find(o => o.orderId === this.orderId)?.token || '';
    if (!this.orderId || !this.token) { this.error.set(this.language.t('لم نجد هذه الفاتورة.', 'We could not find this invoice.')); return; }
    this.api.getOrderReceipt(this.orderId, this.token).subscribe({
      next: data => this.r.set(data),
      error: err => this.error.set(err?.status === 409
        ? this.language.t('تصدر الفاتورة بعد تأكيد الدفع.', 'The invoice is issued once payment is confirmed.')
        : this.language.t('لم نجد هذه الفاتورة.', 'We could not find this invoice.'))
    });
  }

  print() { window.print(); }
  money(v: number) { return `${Number(v || 0).toFixed(2)} ${this.language.isEnglish() ? 'AED' : 'درهم'}`; }
  methodLabel(m: string) { return m === 'Card' ? this.language.t('بطاقة', 'Card') : m === 'WhatsApp' ? this.language.t('واتساب', 'WhatsApp') : this.language.t('نقدًا', 'Cash'); }
  addonNames(addons: { nameAr: string; nameEn: string }[]) { return addons.map(a => this.language.isEnglish() ? (a.nameEn || a.nameAr) : a.nameAr).join(', '); }
}
