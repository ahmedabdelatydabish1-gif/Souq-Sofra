import { Injectable, inject, signal } from '@angular/core';
import { ApiService } from './api.service';
import { AuthService } from './auth.service';

/**
 * Admin alert for WhatsApp orders waiting for payment confirmation (Phase 5).
 * Polls the queue every 30 seconds while staff are in the dashboard, and plays a short
 * sound when the count goes up. Shared by every admin page, so the count survives navigation.
 */
@Injectable({ providedIn: 'root' })
export class PaymentAlertService {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  readonly awaiting = signal(0);
  private timer?: ReturnType<typeof setInterval>;
  private known = -1;

  start() {
    if (this.timer || !this.auth.hasPermission('payments.view')) return;
    this.check();
    this.timer = setInterval(() => this.check(), 30_000);
  }

  stop() {
    clearInterval(this.timer);
    this.timer = undefined;
    this.known = -1;
  }

  private check() {
    if (!this.auth.hasPermission('payments.view')) { this.stop(); return; }
    this.api.getPaymentQueue('whatsapp-awaiting').subscribe({
      next: orders => {
        const count = orders.length;
        if (this.known >= 0 && count > this.known) this.beep();
        this.known = count;
        this.awaiting.set(count);
      },
      error: () => {}
    });
  }

  private beep() {
    try {
      const audio = new AudioContext();
      [0, 0.25].forEach(offset => {
        const osc = audio.createOscillator();
        const gain = audio.createGain();
        osc.frequency.value = 880;
        gain.gain.setValueAtTime(0.15, audio.currentTime + offset);
        gain.gain.exponentialRampToValueAtTime(0.001, audio.currentTime + offset + 0.2);
        osc.connect(gain).connect(audio.destination);
        osc.start(audio.currentTime + offset);
        osc.stop(audio.currentTime + offset + 0.2);
      });
    } catch { /* the browser blocked sound until the user interacts; the badge still shows */ }
  }
}
