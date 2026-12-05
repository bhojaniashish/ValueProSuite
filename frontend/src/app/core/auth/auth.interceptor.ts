import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, from, switchMap, throwError } from 'rxjs';
import { AuthService } from './auth.service';

/** Sign-in endpoints answer 401 for their own reasons; never retry them. */
const AUTH_FLOW = /\/api\/auth\/(login|refresh|logout|forgot-password|reset-password)/;

/**
 * Adds the bearer token to API calls. On a 401 it renews the access token from the refresh cookie once and
 * retries; if the session can't be renewed, the user is sent back to sign in.
 */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const isApi = req.url.startsWith('/api') || req.url.includes('/api/');
  const withToken = (r: HttpRequest<unknown>) => {
    const token = auth.token();
    return token && isApi ? r.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : r;
  };

  return next(withToken(req)).pipe(
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401 || !isApi || AUTH_FLOW.test(req.url) || !auth.token())
        return throwError(() => error);
      return from(auth.refresh()).pipe(
        switchMap((ok) => {
          if (ok) return next(withToken(req));
          auth.expired();
          return throwError(() => error);
        }),
      );
    }),
  );
};
