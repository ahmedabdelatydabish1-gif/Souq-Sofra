import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { map } from 'rxjs';
import { CustomerAuthService } from '../services/customer-auth.service';

/** Customer-only pages. Sends guests to sign-in and brings them back afterwards. */
export const customerGuard: CanActivateFn = (_route, state) => {
  const auth = inject(CustomerAuthService);
  const router = inject(Router);
  return auth.init().pipe(
    map(profile => profile ? true : router.createUrlTree(['/account/login'], { queryParams: { returnUrl: state.url } }))
  );
};
