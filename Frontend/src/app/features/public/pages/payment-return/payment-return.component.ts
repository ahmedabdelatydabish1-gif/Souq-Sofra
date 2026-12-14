import { Component, inject, OnInit } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { LanguageService } from '../../../../core/services/language.service';

/**
 * Landing pages for the card payment provider: /payment/success and /payment/cancel
 * (?orderId=…&t=…). They never decide the payment result — the provider webhook does —
 * they only send the customer on to the order status page, which shows the real status.
 */
@Component({
  selector: 'app-payment-return',
  standalone: true,
  template: `<main class="mx-auto max-w-xl px-4 py-16 text-center font-cairo text-sm text-gray-500">{{ language.t('جارٍ التحقق من حالة الدفع…', 'Checking your payment status…') }}</main>`
})
export class PaymentReturnComponent implements OnInit {
  language = inject(LanguageService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);

  ngOnInit() {
    const query = this.route.snapshot.queryParamMap;
    const orderId = Number(query.get('orderId'));
    const token = query.get('t');
    if (orderId > 0 && token) this.router.navigate(['/order', orderId], { queryParams: { t: token }, replaceUrl: true });
    else this.router.navigate(['/'], { replaceUrl: true });
  }
}
