import { AfterViewInit, Component, ElementRef, NgZone, OnDestroy, ViewChild, effect, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterModule } from '@angular/router';
import { CustomerAuthService } from '../../../core/services/customer-auth.service';
import { LanguageService } from '../../../core/services/language.service';
import { NotificationService } from '../../../core/services/notification.service';
import { CustomerAuthProvider } from '../../../core/models/models';

/**
 * Customer sign-in / sign-up. One screen for both: the first Google sign-in creates the account.
 * Methods are rendered from what the API reports as enabled, so Email and Phone tabs appear here
 * once their providers are switched on, with no layout change.
 */
@Component({
  selector: 'app-customer-login',
  standalone: true,
  imports: [CommonModule, RouterModule],
  template: `
    <section [attr.dir]="language.isEnglish() ? 'ltr' : 'rtl'" class="min-h-[80vh] bg-[radial-gradient(ellipse_at_top,_#fff4e8_0%,_#fffaf5_42%,_#f8f7f4_100%)] px-4 py-10 sm:py-16">
      <div class="mx-auto max-w-md">
        <div class="overflow-hidden rounded-[2rem] border border-orange-100 bg-white shadow-[0_28px_72px_-38px_rgba(104,55,18,.52)]">
          <div class="relative overflow-hidden bg-gradient-to-br from-[#9f3f0d] via-[#b94c10] to-[#d26015] px-6 py-7 text-white">
            <div class="pointer-events-none absolute -end-8 -top-12 h-36 w-36 rounded-full bg-white/10 blur-2xl"></div>
            <div class="relative flex items-center gap-3">
              <span class="flex h-12 w-12 items-center justify-center rounded-2xl bg-white/15 text-2xl ring-1 ring-white/20" aria-hidden="true">👋</span>
              <div>
                <p class="text-xs font-semibold text-orange-100">{{ language.t('سوق وسفرة', 'Souq & Sofra') }}</p>
                <h1 class="mt-0.5 font-baloo text-2xl font-black">{{ language.t('تسجيل الدخول أو إنشاء حساب', 'Sign in or create an account') }}</h1>
              </div>
            </div>
          </div>

          <div class="space-y-6 p-6 sm:p-7">
            <ul class="space-y-2 text-sm text-gray-600">
              <li class="flex items-center gap-2"><span class="text-primary" aria-hidden="true">✓</span>{{ language.t('تابع كل طلباتك الحالية والسابقة', 'Track all your current and past orders') }}</li>
              <li class="flex items-center gap-2"><span class="text-primary" aria-hidden="true">✓</span>{{ language.t('أعد طلب وجباتك المفضلة بضغطة واحدة', 'Reorder your favourites in one tap') }}</li>
            </ul>

            @if (methods().length > 1) {
              <div role="tablist" class="grid gap-1 rounded-2xl bg-gray-100 p-1" [style.grid-template-columns]="'repeat(' + methods().length + ', minmax(0, 1fr))'">
                @for (method of methods(); track method) {
                  <button type="button" role="tab" [attr.aria-selected]="activeMethod() === method" (click)="activeMethod.set(method)"
                    [class.bg-white]="activeMethod() === method" [class.shadow-sm]="activeMethod() === method"
                    class="rounded-xl px-3 py-2 text-xs font-extrabold text-primaryDark transition">{{ methodLabel(method) }}</button>
                }
              </div>
            }

            <!-- Google -->
            <div [hidden]="activeMethod() !== 'google'" class="space-y-3">
              <div #googleButton class="flex min-h-[44px] w-full justify-center"></div>
              @if (loading()) { <p class="text-center text-xs text-gray-500">{{ language.t('جارٍ التحميل…', 'Loading…') }}</p> }
            </div>
            <!-- Future: <app-email-password-form *ngIf="activeMethod() === 'email_password'"> / <app-phone-otp-form …> -->

            @if (error()) { <p role="alert" class="rounded-xl border border-rose-100 bg-rose-50 p-3 text-xs leading-5 text-rose-700">{{ error() }}</p> }
            @if (unavailable()) {
              <p class="rounded-xl border border-amber-200 bg-amber-50 p-3 text-xs leading-5 text-amber-800">{{ language.t('تسجيل الدخول غير متاح حالياً. يمكنك متابعة الطلب كزائر.', 'Sign-in is not available right now. You can still order as a guest.') }}</p>
            }

            <p class="text-center text-[11px] leading-5 text-gray-500">
              {{ language.t('بالمتابعة فإنك توافق على', 'By continuing you agree to the') }}
              <a routerLink="/policies/terms" class="font-bold text-[#16834b] underline">{{ language.t('الشروط والأحكام', 'Terms') }}</a>
              {{ language.t('و', 'and') }}
              <a routerLink="/policies/privacy" class="font-bold text-[#16834b] underline">{{ language.t('سياسة الخصوصية', 'Privacy policy') }}</a>.
            </p>
            <div class="flex items-center justify-between border-t border-gray-100 pt-4 text-xs">
              <a routerLink="/menu" class="font-bold text-primaryDark hover:text-primary">{{ language.t('متابعة كزائر', 'Continue as guest') }}</a>
              <a routerLink="/admin/login" class="text-gray-400 hover:text-gray-600">{{ language.t('دخول الموظفين', 'Staff sign-in') }}</a>
            </div>
          </div>
        </div>
      </div>
    </section>
  `
})
export class CustomerLoginComponent implements AfterViewInit, OnDestroy {
  @ViewChild('googleButton') googleButton?: ElementRef<HTMLElement>;
  private auth = inject(CustomerAuthService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private zone = inject(NgZone);
  private notifications = inject(NotificationService);
  language = inject(LanguageService);

  methods = signal<CustomerAuthProvider[]>([]);
  activeMethod = signal<CustomerAuthProvider>('google');
  loading = signal(true);
  error = signal('');
  unavailable = signal(false);
  private destroyed = false;

  constructor() {
    // Re-render the Google button when the language changes so its text matches.
    effect(() => {
      this.language.isEnglish();
      if (this.methods().includes('google')) queueMicrotask(() => this.renderGoogle());
    });
  }

  ngAfterViewInit() {
    this.auth.init().subscribe(profile => { if (profile) this.goBack(); });
    this.auth.providers().subscribe({
      next: result => {
        this.methods.set(result.providers);
        if (result.providers.length) this.activeMethod.set(result.providers[0]);
        else { this.unavailable.set(true); this.loading.set(false); }
      },
      error: () => { this.unavailable.set(true); this.loading.set(false); }
    });
  }

  ngOnDestroy() { this.destroyed = true; }

  methodLabel(method: CustomerAuthProvider): string {
    if (method === 'google') return 'Google';
    if (method === 'email_password') return this.language.t('البريد الإلكتروني', 'Email');
    return this.language.t('رقم الجوال', 'Phone');
  }

  private async renderGoogle() {
    const host = this.googleButton?.nativeElement;
    if (!host || this.destroyed) return;
    try {
      await this.auth.renderGoogleButton(host, {
        locale: this.language.isEnglish() ? 'en' : 'ar',
        onResult: result => this.zone.run(() => {
          if (result.ok) {
            this.notifications.show(result.isNewCustomer
              ? this.language.t('أهلاً بك! تم إنشاء حسابك.', 'Welcome! Your account has been created.')
              : this.language.t('أهلاً بعودتك!', 'Welcome back!'), 'success');
            this.goBack();
          } else {
            this.error.set(this.errorText(result.code, result.message));
          }
        })
      });
      this.error.set('');
    } catch {
      this.error.set(this.language.t('تعذر تحميل تسجيل الدخول عبر Google. تحقق من الاتصال وحاول مرة أخرى.', 'Could not load Google sign-in. Check your connection and try again.'));
    } finally {
      this.loading.set(false);
    }
  }

  private errorText(code?: string, message?: string): string {
    switch (code) {
      case 'email_not_verified': return this.language.t('بريد حساب Google غير مُفعّل.', 'Your Google account email is not verified.');
      case 'account_disabled': return this.language.t('تم إيقاف هذا الحساب. تواصل معنا للمساعدة.', 'This account has been disabled. Please contact us.');
      case 'provider_disabled': return this.language.t('تسجيل الدخول عبر Google غير متاح حالياً.', 'Google sign-in is not available right now.');
      case undefined: case null: case '': return this.language.t('لم يكتمل تسجيل الدخول. حاول مرة أخرى.', 'Sign-in was not completed. Please try again.');
      default: return this.language.isEnglish() ? (message || 'Sign-in failed. Please try again.') : 'تعذر تسجيل الدخول. حاول مرة أخرى.';
    }
  }

  private goBack() {
    const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');
    // Only same-site paths: never redirect to another origin.
    const safe = returnUrl && returnUrl.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/account/orders';
    this.router.navigateByUrl(safe);
  }
}
