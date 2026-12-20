import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, catchError, finalize, firstValueFrom, map, of, shareReplay, tap, throwError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CustomerAuthProviders, CustomerProfile } from '../models/models';

declare global {
  interface Window { google?: any; }
}

/**
 * Storefront customer session. Tokens live only in HttpOnly cookies set by the API; this service never sees them.
 * It keeps the signed-in profile and runs the provider flows (Google today; email/phone slot in as new methods).
 */
@Injectable({ providedIn: 'root' })
export class CustomerAuthService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = `${environment.apiOrigin}/api/customer-auth`;
  /** Not a secret: only tells us whether a /me call is worth making on page load. */
  private readonly hintKey = 'souq_sofra_customer_signed_in';

  readonly customer = signal<CustomerProfile | null>(null);
  readonly isSignedIn = computed(() => !!this.customer());
  /** True once the startup session check has finished. */
  readonly ready = signal(false);

  private refresh$: Observable<CustomerProfile | null> | null = null;
  private init$: Observable<CustomerProfile | null> | null = null;
  private providers$: Observable<CustomerAuthProviders> | null = null;
  private gisScript: Promise<void> | null = null;

  /** Restores the session from cookies. Safe to call many times. */
  init(): Observable<CustomerProfile | null> {
    const current = this.customer();
    if (current) return of(current);
    if (this.init$) return this.init$;
    if (!this.hasHint()) {
      this.ready.set(true);
      this.init$ = of(null);
      return this.init$;
    }
    this.init$ = this.http.get<CustomerProfile>(`${this.apiUrl}/me`).pipe(
      catchError(error => error?.status === 401 ? this.refresh() : throwError(() => error)),
      tap(profile => this.setCustomer(profile)),
      // Network failure: report "not signed in" for now, but allow a later retry.
      catchError(() => { this.init$ = null; return of(null); }),
      finalize(() => this.ready.set(true)),
      shareReplay(1)
    );
    return this.init$;
  }

  /** Rotates the refresh cookie. Concurrent callers share one request. */
  refresh(): Observable<CustomerProfile | null> {
    if (!this.refresh$) {
      this.refresh$ = this.http.post<CustomerProfile>(`${this.apiUrl}/refresh`, {}).pipe(
        tap(profile => this.setCustomer(profile)),
        // Only a definite "no session" answer signs the customer out; network errors keep the local hint.
        catchError(error => { if (error?.status === 401 || error?.status === 403) this.setCustomer(null); return throwError(() => error); }),
        finalize(() => { this.refresh$ = null; }),
        shareReplay(1)
      );
    }
    return this.refresh$;
  }

  providers(): Observable<CustomerAuthProviders> {
    this.providers$ ??= this.http.get<CustomerAuthProviders>(`${this.apiUrl}/providers`).pipe(
      catchError(error => { this.providers$ = null; return throwError(() => error); }),
      shareReplay(1)
    );
    return this.providers$;
  }

  logout(): Observable<void> {
    return this.http.post<void>(`${this.apiUrl}/logout`, {}).pipe(
      catchError(() => of(void 0)),
      tap(() => this.setCustomer(null))
    );
  }

  /** Marks the local session as ended (e.g. the server rejected the refresh token). */
  clearLocalSession() { this.setCustomer(null); }

  // ── Google (Google Identity Services, ID-token flow) ─────────────────────────────

  /**
   * Renders the official Google button into `host`. Every attempt gets a fresh server nonce, which the API
   * checks against the ID token, so a token captured elsewhere cannot be replayed.
   */
  async renderGoogleButton(host: HTMLElement, options: { locale: string; onResult: (result: { ok: true; isNewCustomer: boolean } | { ok: false; message?: string; code?: string }) => void }) {
    const { googleClientId } = await firstValueFrom(this.providers());
    if (!googleClientId) throw new Error('google_disabled');
    await this.loadGoogleScript();

    const arm = async () => {
      const { nonce } = await firstValueFrom(this.http.post<{ nonce: string }>(`${this.apiUrl}/google/nonce`, {}));
      window.google.accounts.id.initialize({
        client_id: googleClientId,
        nonce,
        ux_mode: 'popup',
        auto_select: false,
        cancel_on_tap_outside: true,
        use_fedcm_for_prompt: true,
        callback: (response: { credential?: string }) => {
          if (!response?.credential) { options.onResult({ ok: false }); return; }
          this.http.post<{ isNewCustomer: boolean; customer: CustomerProfile }>(`${this.apiUrl}/google`, { credential: response.credential }).subscribe({
            next: result => { this.setCustomer(result.customer); options.onResult({ ok: true, isNewCustomer: result.isNewCustomer }); },
            error: error => {
              options.onResult({ ok: false, message: error?.error?.message, code: error?.error?.code });
              // The nonce was consumed; prepare a new one so the customer can try again straight away.
              arm().catch(() => {});
            }
          });
        }
      });
      host.innerHTML = '';
      window.google.accounts.id.renderButton(host, {
        type: 'standard', theme: 'outline', size: 'large', shape: 'pill', text: 'continue_with',
        logo_alignment: 'center', width: Math.min(host.clientWidth || 320, 400), locale: options.locale
      });
    };
    await arm();
  }

  private loadGoogleScript(): Promise<void> {
    if (window.google?.accounts?.id) return Promise.resolve();
    this.gisScript ??= new Promise<void>((resolve, reject) => {
      const script = document.createElement('script');
      script.src = 'https://accounts.google.com/gsi/client';
      script.async = true;
      script.defer = true;
      script.onload = () => resolve();
      script.onerror = () => { this.gisScript = null; reject(new Error('google_script')); };
      document.head.appendChild(script);
    });
    return this.gisScript;
  }

  private setCustomer(profile: CustomerProfile | null) {
    this.customer.set(profile);
    // Signed out: forget the cached startup result so the next check reflects the new state.
    if (!profile) this.init$ = null;
    try {
      if (profile) localStorage.setItem(this.hintKey, '1');
      else localStorage.removeItem(this.hintKey);
    } catch { /* storage unavailable */ }
  }

  private hasHint(): boolean {
    try { return localStorage.getItem(this.hintKey) === '1'; } catch { return false; }
  }
}

/** Resolves to true when signed in, after the startup check. */
export function waitForCustomer(auth: CustomerAuthService): Observable<boolean> {
  return auth.init().pipe(map(profile => !!profile));
}
