import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CustomerAuthService } from '../services/customer-auth.service';

const api = `${environment.apiOrigin}/api`;

/** Requests that carry the customer's cookie session. */
function isCustomerCall(req: HttpRequest<unknown>): boolean {
  return req.url.startsWith(`${api}/customer`) ||
    // Checkout: lets the API link the order to the signed-in customer. The customer id comes from the cookie, never the body.
    (req.method === 'POST' && req.url === `${api}/orders`);
}

/**
 * Sends the HttpOnly session cookies and the anti-CSRF header on customer calls, and on a 401 from a
 * customer endpoint silently rotates the refresh cookie once and retries.
 */
export const customerInterceptor: HttpInterceptorFn = (req, next) => {
  if (!isCustomerCall(req)) return next(req);

  const auth = inject(CustomerAuthService);
  const withSession = req.clone({ withCredentials: true, setHeaders: { 'X-Customer-Request': '1' } });
  const isAuthEndpoint = req.url.startsWith(`${api}/customer-auth`);

  return next(withSession).pipe(
    catchError((error: HttpErrorResponse) => {
      if (error.status !== 401 || isAuthEndpoint || req.url === `${api}/orders`) return throwError(() => error);
      return auth.refresh().pipe(
        catchError(() => { auth.clearLocalSession(); return throwError(() => error); }),
        switchMap(() => next(withSession))
      );
    })
  );
};
