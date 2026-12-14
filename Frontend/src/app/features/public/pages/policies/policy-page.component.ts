import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterModule } from '@angular/router';
import { ApiService } from '../../../../core/services/api.service';
import { LanguageService } from '../../../../core/services/language.service';
import { DeliveryZone, SiteSettings } from '../../../../core/models/models';
import { mergeDeliveryZones, readDeliveryZones } from '../../../../core/utils/delivery-zone-settings';

export type PolicyKey = 'refund' | 'delivery' | 'terms' | 'privacy';

interface PolicySection { titleAr: string; titleEn: string; ar: string[]; en: string[]; }

/**
 * Public legal pages required by card payment providers.
 * Text is a starting template: business details come from SiteSettings and
 * the owner (or a legal adviser) must review the wording before going live.
 */
@Component({
  selector: 'app-policy-page',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <main [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="mx-auto max-w-4xl px-4 py-8 font-cairo sm:px-6 sm:py-12">
      <nav class="mb-6 flex flex-wrap gap-2 text-xs" [attr.aria-label]="language.t('صفحات السياسات', 'Policy pages')">
        @for (link of links; track link.key) {
          <a [routerLink]="'/policies/' + link.key"
             [class]="link.key === policy() ? 'rounded-full bg-[#f58229] px-4 py-2 font-bold text-white' : 'rounded-full border border-orange-100 bg-white px-4 py-2 font-bold text-gray-700 hover:bg-orange-50'">
            {{ language.t(link.ar, link.en) }}
          </a>
        }
      </nav>

      <header class="mb-8 rounded-[2rem] bg-gradient-to-br from-orange-600 via-orange-500 to-amber-400 px-6 py-10 text-white shadow-xl sm:px-10">
        <h1 class="font-baloo text-3xl font-black sm:text-4xl">{{ title() }}</h1>
        <p class="mt-2 text-sm text-white/90">{{ businessName() }}@if (lastUpdated()) { · {{ language.t('آخر تحديث', 'Last updated') }}: {{ lastUpdated() }} }</p>
      </header>

      <article class="space-y-6 rounded-[1.75rem] border border-orange-100 bg-white p-6 text-sm leading-8 text-gray-700 shadow-sm sm:p-10">
        @for (section of sections(); track section.titleEn) {
          <section>
            <h2 class="mb-2 font-baloo text-lg font-bold text-gray-900">{{ language.t(section.titleAr, section.titleEn) }}</h2>
            <ul class="list-disc space-y-1 ps-5">
              @for (line of (language.isEnglish() ? section.en : section.ar); track $index) { <li>{{ line }}</li> }
            </ul>
          </section>
        }

        @if (policy() === 'delivery' && zones().length) {
          <section>
            <h2 class="mb-3 font-baloo text-lg font-bold text-gray-900">{{ language.t('مناطق ورسوم التوصيل الحالية', 'Current delivery areas & fees') }}</h2>
            <div class="overflow-x-auto rounded-2xl border border-gray-100">
              <table class="w-full text-start text-xs">
                <thead class="bg-orange-50 text-gray-800">
                  <tr><th class="px-4 py-2 text-start">{{ language.t('الإمارة', 'Emirate') }}</th><th class="px-4 py-2 text-start">{{ language.t('المنطقة', 'Area') }}</th><th class="px-4 py-2 text-start">{{ language.t('الرسوم', 'Fee') }}</th></tr>
                </thead>
                <tbody>
                  @for (zone of zones(); track zone.id) {
                    <tr class="border-t border-gray-100">
                      <td class="px-4 py-2">{{ language.isEnglish() ? (zone.emirateEn || zone.emirate) : zone.emirate }}</td>
                      <td class="px-4 py-2">{{ language.isEnglish() ? (zone.nameEn || zone.name) : zone.name }}</td>
                      <td class="px-4 py-2">{{ zone.fee }} {{ language.t('درهم', 'AED') }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </section>
        }

        <section class="rounded-2xl bg-orange-50/60 p-5">
          <h2 class="mb-2 font-baloo text-lg font-bold text-gray-900">{{ language.t('بيانات النشاط والتواصل', 'Business & contact details') }}</h2>
          <ul class="space-y-1 text-xs sm:text-sm">
            <li>{{ language.t('الاسم القانوني', 'Legal name') }}: {{ businessName() }}</li>
            @if (s()['TradeLicenseNumber']) { <li>{{ language.t('رقم الرخصة التجارية', 'Trade license no.') }}: <span dir="ltr">{{ s()['TradeLicenseNumber'] }}</span></li> }
            @if (s()['VatTrn']) { <li>{{ language.t('الرقم الضريبي (TRN)', 'VAT TRN') }}: <span dir="ltr">{{ s()['VatTrn'] }}</span></li> }
            @if (supportPhone()) { <li>{{ language.t('الهاتف', 'Phone') }}: <a [href]="'tel:' + digits(supportPhone())" dir="ltr" class="underline">{{ supportPhone() }}</a></li> }
            @if (s()['WhatsApp']) { <li>{{ language.t('واتساب', 'WhatsApp') }}: <a [href]="'https://wa.me/' + digits(s()['WhatsApp'])" target="_blank" rel="noopener noreferrer" dir="ltr" class="underline">{{ s()['WhatsApp'] }}</a></li> }
            @if (s()['SupportEmail']) { <li>{{ language.t('البريد الإلكتروني', 'Email') }}: <a [href]="'mailto:' + s()['SupportEmail']" dir="ltr" class="underline">{{ s()['SupportEmail'] }}</a></li> }
          </ul>
        </section>
      </article>
    </main>
  `
})
export class PolicyPageComponent implements OnInit {
  language = inject(LanguageService);
  private api = inject(ApiService);
  private route = inject(ActivatedRoute);

  readonly links: { key: PolicyKey; ar: string; en: string }[] = [
    { key: 'refund', ar: 'الاسترجاع والإلغاء', en: 'Refund & cancellation' },
    { key: 'delivery', ar: 'التوصيل والاستلام', en: 'Delivery & pickup' },
    { key: 'terms', ar: 'الشروط والأحكام', en: 'Terms & conditions' },
    { key: 'privacy', ar: 'سياسة الخصوصية', en: 'Privacy policy' }
  ];

  policy = signal<PolicyKey>('terms');
  s = signal<SiteSettings>({});
  zones = signal<DeliveryZone[]>([]);

  businessName = computed(() => this.language.isEnglish()
    ? (this.s()['LegalBusinessNameEn'] || 'Souq & Sofra')
    : (this.s()['LegalBusinessName'] || 'سوق وسفرة'));
  supportPhone = computed(() => this.s()['SupportPhone'] || this.s()['PhoneNumber'] || '');
  lastUpdated = computed(() => this.s()['PoliciesLastUpdated'] || '');
  vatRate = computed(() => (this.s()['VATPercentage'] || '5%').replace('%', '').trim() + '%');
  title = computed(() => {
    const link = this.links.find(item => item.key === this.policy())!;
    return this.language.t(link.ar, link.en);
  });
  sections = computed(() => this.content(this.policy()));

  ngOnInit() {
    this.route.data.subscribe(data => this.policy.set((data['policy'] as PolicyKey) || 'terms'));
    this.api.getSettings().subscribe({
      next: settings => {
        this.s.set(settings || {});
        this.zones.set(mergeDeliveryZones(readDeliveryZones(settings)).filter(zone => zone.enabled));
      },
      error: () => {}
    });
  }

  digits(value?: string): string { return (value || '').replace(/\D/g, ''); }

  private content(policy: PolicyKey): PolicySection[] {
    const vat = this.vatRate();
    switch (policy) {
      case 'refund': return [
        { titleAr: 'إلغاء الطلب', titleEn: 'Cancelling an order',
          ar: ['يمكن إلغاء الطلب مجاناً قبل بدء تحضيره، بالتواصل معنا عبر الهاتف أو الواتساب مع ذكر رقم الطلب.', 'بعد بدء التحضير لا يمكن إلغاء الطلب لأن الطعام يُحضّر طازجاً خصيصاً لك.', 'الطلبات غير المدفوعة (بطاقة أو واتساب) تُلغى تلقائياً إذا لم يكتمل الدفع خلال المدة المحددة.'],
          en: ['You can cancel free of charge before preparation starts by contacting us by phone or WhatsApp with your order number.', 'Once preparation has started the order cannot be cancelled, as food is prepared fresh for you.', 'Unpaid orders (card or WhatsApp) are cancelled automatically if payment is not completed within the set time.'] },
        { titleAr: 'الشكاوى والجودة', titleEn: 'Complaints & quality',
          ar: ['إذا وصلك صنف خاطئ أو ناقص أو به مشكلة في الجودة، تواصل معنا خلال 24 ساعة مع صورة للطلب.', 'بعد المراجعة نقدم استبدال الصنف أو استرداداً كاملاً أو جزئياً حسب الحالة.'],
          en: ['If an item is wrong, missing, or has a quality issue, contact us within 24 hours with a photo of the order.', 'After review we will replace the item or issue a full or partial refund, depending on the case.'] },
        { titleAr: 'طريقة الاسترداد', titleEn: 'How refunds are paid',
          ar: ['الدفع بالبطاقة: يُعاد المبلغ إلى نفس البطاقة المستخدمة، ويظهر عادة خلال 5 إلى 14 يوم عمل حسب البنك.', 'الدفع النقدي: يُعاد المبلغ نقداً في الفرع أو عبر التحويل البنكي.', 'الدفع عبر واتساب: يُعاد المبلغ بنفس الوسيلة المستخدمة في الدفع (مثل التحويل البنكي).', 'رسوم التوصيل لا تُسترد إذا تم توصيل الطلب بنجاح، إلا إذا كان الخطأ من جهتنا.'],
          en: ['Card payments: refunded to the same card, usually visible within 5 to 14 business days depending on your bank.', 'Cash payments: refunded in cash at the branch or by bank transfer.', 'WhatsApp payments: refunded by the same method used to pay (for example, bank transfer).', 'Delivery fees are not refunded once an order is delivered, unless the problem was our fault.'] }
      ];
      case 'delivery': return [
        { titleAr: 'التوصيل', titleEn: 'Delivery',
          ar: ['نوصل داخل المناطق المتاحة في دولة الإمارات الموضحة أدناه، وتختلف الرسوم حسب المنطقة.', 'تُعرض رسوم التوصيل في السلة قبل تأكيد الطلب.', 'يتراوح وقت التوصيل المتوقع عادة بين 30 و60 دقيقة حسب المنطقة وضغط الطلبات.', 'يرجى تحديد موقعك على الخريطة بدقة وإبقاء هاتفك متاحاً ليتواصل معك المندوب.'],
          en: ['We deliver within the UAE areas listed below; fees vary by area.', 'The delivery fee is shown in the cart before you confirm your order.', 'Estimated delivery time is usually 30 to 60 minutes, depending on area and demand.', 'Please pin your location accurately on the map and keep your phone available for the driver.'] },
        { titleAr: 'الاستلام من الفرع', titleEn: 'Branch pickup',
          ar: ['يمكنك اختيار الاستلام من الفرع بدون رسوم توصيل.', 'سنبلغك عندما يصبح طلبك جاهزاً، ويرجى ذكر رقم الطلب عند الاستلام.'],
          en: ['You can choose pickup from the branch with no delivery fee.', 'We will let you know when your order is ready; please give your order number when collecting.'] },
        { titleAr: 'تعذر التوصيل', titleEn: 'Failed delivery',
          ar: ['إذا تعذر الوصول إليك أو إلى العنوان، يحاول المندوب التواصل معك. قد يُلغى الطلب بعد عدة محاولات دون رد.'],
          en: ['If we cannot reach you or the address, the driver will try to contact you. The order may be cancelled after several unanswered attempts.'] }
      ];
      case 'terms': return [
        { titleAr: 'الأسعار', titleEn: 'Prices',
          ar: [`جميع الأسعار بالدرهم الإماراتي وتشمل ضريبة القيمة المضافة (${vat}) حيثما تنطبق.`, 'يتم احتساب المبلغ النهائي على خوادمنا عند تأكيد الطلب، ويُعتمد السعر الظاهر وقت الطلب.'],
          en: [`All prices are in UAE dirhams (AED) and include VAT (${vat}) where applicable.`, 'The final amount is calculated on our servers when you confirm, and the price shown at the time of ordering applies.'] },
        { titleAr: 'طرق الدفع', titleEn: 'Payment methods',
          ar: ['الدفع أونلاين بالبطاقة عبر بوابة دفع آمنة ومعتمدة.', 'الدفع نقداً في الفرع أو للمندوب عند التوصيل.', 'الدفع عبر واتساب، ويُعتمد الطلب بعد تأكيد المطعم لاستلام المبلغ.', 'لن نطلب منك أبداً بيانات بطاقتك عبر واتساب أو الهاتف.'],
          en: ['Online card payment through a secure, certified payment gateway.', 'Cash at the branch or to the driver on delivery.', 'Payment via WhatsApp; the order is accepted once the restaurant confirms the payment.', 'We will never ask for your card details over WhatsApp or by phone.'] },
        { titleAr: 'قبول الطلب', titleEn: 'Order acceptance',
          ar: ['يُعد الطلب مقبولاً بعد ظهور رقم الطلب وتأكيد الدفع عند الحاجة.', 'يحق لنا رفض أو إلغاء طلب في حال عدم توفر صنف أو خارج منطقة التوصيل أو الاشتباه في إساءة الاستخدام، مع استرداد أي مبلغ مدفوع.'],
          en: ['An order is accepted once you receive an order number and, where needed, payment is confirmed.', 'We may refuse or cancel an order if an item is unavailable, the address is outside our delivery area, or misuse is suspected; any amount paid will be refunded.'] },
        { titleAr: 'الحساسية والمكونات', titleEn: 'Allergies & ingredients',
          ar: ['يرجى إبلاغنا بأي حساسية في ملاحظات الطلب. تُحضّر الأطعمة في مطبخ يتعامل مع القمح والحليب والمكسرات والسمسم والبيض.'],
          en: ['Please tell us about any allergy in the order notes. Food is prepared in a kitchen that handles wheat, milk, nuts, sesame and eggs.'] },
        { titleAr: 'القانون المطبق', titleEn: 'Governing law',
          ar: ['تخضع هذه الشروط لقوانين دولة الإمارات العربية المتحدة وإمارة أبوظبي.'],
          en: ['These terms are governed by the laws of the United Arab Emirates and the Emirate of Abu Dhabi.'] }
      ];
      case 'privacy': return [
        { titleAr: 'البيانات التي نجمعها', titleEn: 'Data we collect',
          ar: ['الاسم ورقم الهاتف والبريد الإلكتروني (اختياري).', 'عنوان التوصيل وموقعك على الخريطة عند اختيار التوصيل.', 'تفاصيل الطلب والملاحظات وسجل الطلبات.', 'بيانات استخدام مجهولة للموقع (الصفحات التي تمت زيارتها) لتحسين الخدمة.'],
          en: ['Your name, phone number, and email (optional).', 'Your delivery address and map location when you choose delivery.', 'Order details, notes, and order history.', 'Anonymous site usage data (pages visited) to improve the service.'] },
        { titleAr: 'كيف نستخدمها', titleEn: 'How we use it',
          ar: ['لتحضير طلبك وتوصيله والتواصل معك بخصوصه.', 'لإصدار الفواتير الضريبية والالتزام بالمتطلبات القانونية.', 'لا نبيع بياناتك ولا نشاركها لأغراض تسويقية مع أطراف أخرى.'],
          en: ['To prepare and deliver your order and contact you about it.', 'To issue tax invoices and meet legal requirements.', 'We do not sell your data or share it with others for marketing.'] },
        { titleAr: 'المدفوعات', titleEn: 'Payments',
          ar: ['تتم معالجة الدفع بالبطاقة بالكامل لدى مزود دفع معتمد. لا نستلم أو نخزن رقم بطاقتك على خوادمنا.'],
          en: ['Card payments are processed entirely by a certified payment provider. We never receive or store your card number on our servers.'] },
        { titleAr: 'حقوقك', titleEn: 'Your rights',
          ar: ['يمكنك طلب الاطلاع على بياناتك أو تصحيحها أو حذفها بالتواصل معنا، وفق قانون حماية البيانات الشخصية في دولة الإمارات.', 'نحتفظ بسجلات الطلبات والفواتير للمدة التي يتطلبها القانون.'],
          en: ['You may ask to access, correct, or delete your data by contacting us, in line with the UAE Personal Data Protection Law.', 'We keep order and invoice records for as long as the law requires.'] }
      ];
    }
  }
}
