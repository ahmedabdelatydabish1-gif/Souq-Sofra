import { ApplicationConfig, ENVIRONMENT_INITIALIZER, inject, provideZoneChangeDetection } from '@angular/core';
import { ScrollRestorationService } from './core/services/scroll-restoration.service';
import { provideRouter } from '@angular/router';
import { routes } from './app.routes';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { authInterceptor } from './core/interceptors/auth.interceptor';
import { customerInterceptor } from './core/interceptors/customer.interceptor';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZoneChangeDetection({ eventCoalescing: true }),
    provideRouter(routes),
    // Scroll-to-top on new pages, exact restore on back/forward and reload (see service docs).
    { provide: ENVIRONMENT_INITIALIZER, multi: true, useValue: () => inject(ScrollRestorationService).init() },
    provideHttpClient(withInterceptors([authInterceptor, customerInterceptor]))
  ]
};
