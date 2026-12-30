import { HttpInterceptorFn, HttpErrorResponse } from '@angular/common/http';
import { catchError } from 'rxjs/operators';
import { throwError } from 'rxjs';

export interface ProblemDetails {
  title: string;
  detail: string;
  status: number;
  instance: string;
  traceId?: string;
  validationErrors?: Record<string, string[]>;
}

/**
 * An error that has lost its HttpErrorResponse wrapper but kept the status code.
 *
 * The interceptor replaces the error with a plain Error carrying a readable message, which
 * is what the UI shows — but it also threw away the status, so no caller could tell a 404
 * from a 500. Carrying it across keeps "not found" branchable without re-reading the body.
 */
export interface InterceptedError extends Error {
  status?: number;
}

export const errorInterceptor: HttpInterceptorFn = (req, next) => {
  return next(req).pipe(
    catchError((error: HttpErrorResponse) => {
      let message = 'An unexpected error occurred.';

      if (error.error instanceof Error) {
        message = error.error.message;
      } else if (error.error && typeof error.error === 'object' && 'detail' in error.error) {
        const details = error.error as ProblemDetails;
        message = details.detail || details.title || message;
      } else if (typeof error.error === 'string') {
        message = error.error;
      }

      console.error(`[HTTP ${error.status}] ${message}`);
      const wrapped = new Error(message) as InterceptedError;
      wrapped.status = error.status;
      return throwError(() => wrapped);
    })
  );
};
