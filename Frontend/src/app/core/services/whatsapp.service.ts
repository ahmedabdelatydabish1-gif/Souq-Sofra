import { Injectable, inject } from '@angular/core';
import { Observable, tap } from 'rxjs';
import { ApiService, PaymentIssue, WhatsAppLink } from './api.service';
import { LanguageService } from './language.service';

/**
 * The one way the storefront opens the restaurant's WhatsApp. The message text is always built by the API
 * from the saved order (including the signed-in account's name); the browser never composes it.
 */
@Injectable({ providedIn: 'root' })
export class WhatsAppService {
  private api = inject(ApiService);
  private language = inject(LanguageService);

  private get lang(): 'ar' | 'en' { return this.language.isEnglish() ? 'en' : 'ar'; }

  /** Order confirmation (Cash, WhatsApp, or a paid card order). Records the confirmation, then opens WhatsApp. */
  confirmOrder(orderId: number, token: string): Observable<WhatsAppLink> {
    return this.api.confirmOrderViaWhatsApp(orderId, token, this.lang).pipe(tap(link => this.open(link.url)));
  }

  /** Asks the restaurant for help with a payment problem; the message includes the order and the problem. */
  reportPaymentIssue(orderId: number, token: string, issue: PaymentIssue): Observable<WhatsAppLink> {
    return this.api.getOrderWhatsAppMessage(orderId, token, this.lang, 'payment-issue', issue).pipe(tap(link => this.open(link.url)));
  }

  private open(url: string) {
    // Same tab: popup blockers do not stop it, and the WhatsApp app takes over on phones.
    window.location.href = url;
  }
}
