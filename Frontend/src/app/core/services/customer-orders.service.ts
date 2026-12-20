import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CheckoutPrefill, CustomerOrderDetail, CustomerOrderPage, ReorderPreview } from '../models/models';

@Injectable({ providedIn: 'root' })
export class CustomerOrdersService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = `${environment.apiOrigin}/api/customer/orders`;

  list(scope: 'active' | 'past' | 'all', page = 1, pageSize = 10): Observable<CustomerOrderPage> {
    const params = new HttpParams().set('scope', scope).set('page', page).set('pageSize', pageSize);
    return this.http.get<CustomerOrderPage>(this.apiUrl, { params });
  }

  get(orderId: number): Observable<CustomerOrderDetail> {
    return this.http.get<CustomerOrderDetail>(`${this.apiUrl}/${orderId}`);
  }

  /** Cancels an unpaid card order, or a paid one not yet confirmed (refunded in full). */
  cancel(orderId: number): Observable<{ success: boolean; orderStatus: string; paymentStatus: string; refund: 'none' | 'pending' | 'refunded' }> {
    return this.http.post<{ success: boolean; orderStatus: string; paymentStatus: string; refund: 'none' | 'pending' | 'refunded' }>(`${this.apiUrl}/${orderId}/cancel`, {});
  }

  /** Switches an unpaid card order to Cash or WhatsApp. */
  changePaymentMethod(orderId: number, paymentMethod: 'Cash' | 'WhatsApp'): Observable<{ success: boolean; paymentMethod: string; paymentStatus: string }> {
    return this.http.post<{ success: boolean; paymentMethod: string; paymentStatus: string }>(`${this.apiUrl}/${orderId}/payment-method`, { paymentMethod });
  }

  /** Live re-validation of a past order: availability and current prices. Nothing is created. */
  reorderPreview(orderId: number): Observable<ReorderPreview> {
    return this.http.post<ReorderPreview>(`${this.apiUrl}/${orderId}/reorder-preview`, {});
  }
}

/** Hands checkout details from a reorder to the cart page (one use, kept for the browser tab only). */
@Injectable({ providedIn: 'root' })
export class CheckoutPrefillService {
  private readonly key = 'souq_sofra_checkout_prefill';

  set(prefill: CheckoutPrefill) {
    try { sessionStorage.setItem(this.key, JSON.stringify(prefill)); } catch { /* storage unavailable */ }
  }

  take(): CheckoutPrefill | null {
    try {
      const raw = sessionStorage.getItem(this.key);
      sessionStorage.removeItem(this.key);
      return raw ? JSON.parse(raw) as CheckoutPrefill : null;
    } catch { return null; }
  }
}
