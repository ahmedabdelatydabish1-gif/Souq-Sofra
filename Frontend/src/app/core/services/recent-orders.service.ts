import { Injectable, signal } from '@angular/core';

export interface RecentOrder { orderId: number; orderNumber: string; token: string; createdAt: string; }

/** Remembers the customer's last orders on this device so they can reopen the status page. */
@Injectable({ providedIn: 'root' })
export class RecentOrdersService {
  private readonly key = 'souqsofra.recentOrders';
  private readonly max = 10;
  readonly orders = signal<RecentOrder[]>(this.read());

  add(order: RecentOrder) {
    const next = [order, ...this.orders().filter(item => item.orderId !== order.orderId)].slice(0, this.max);
    this.orders.set(next);
    try { localStorage.setItem(this.key, JSON.stringify(next)); } catch { /* storage full or disabled */ }
  }

  private read(): RecentOrder[] {
    try {
      const parsed = JSON.parse(localStorage.getItem(this.key) || '[]');
      return Array.isArray(parsed) ? parsed.filter(item => item && typeof item.orderId === 'number' && typeof item.token === 'string') : [];
    } catch { return []; }
  }
}
