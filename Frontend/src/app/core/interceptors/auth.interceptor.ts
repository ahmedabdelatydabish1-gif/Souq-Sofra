import { HttpInterceptorFn, HttpErrorResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../services/auth.service';

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const token = auth.getToken();

  // Customer requests use their own cookie session (see customer.interceptor.ts), never the staff token.
  const isCustomerRequest = req.url.includes('/api/customer');

  let authReq = req;
  if (token && !isCustomerRequest) {
    authReq = req.clone({
      setHeaders: {
        Authorization: `Bearer ${token}`
      }
    });
  }

  return next(authReq).pipe(
    catchError((error: HttpErrorResponse) => {
      // If unauthorized on a protected endpoint, clear auth and navigate to admin login
      if (error.status === 401 && !isCustomerRequest && !req.url.includes('/auth/login')) {
        auth.logout();
        router.navigate(['/admin/login']);
      }
      return throwError(() => error);
    })
  );
};
