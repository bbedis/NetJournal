import { HttpInterceptorFn, HttpErrorResponse } from '@angular/common/http';
import { catchError } from 'rxjs/operators';
import { throwError } from 'rxjs';

export interface ProblemDetails {
  title: string;
  detail?: string;
  status: number;
  instance: string;
  traceId?: string;
  /** Results.ValidationProblem puts the per-field messages here, not in `detail`. */
  errors?: Record<string, string[]>;
}

export const errorInterceptor: HttpInterceptorFn = (req, next) => {
  return next(req).pipe(
    catchError((error: HttpErrorResponse) => {
      let message = 'An unexpected error occurred.';

      if (error.error instanceof Error) {
        message = error.error.message;
      } else if (error.error && typeof error.error === 'object') {
        const details = error.error as ProblemDetails;
        const fields = details.errors ? Object.values(details.errors).flat() : [];
        message = details.detail || details.title || message;
        // A 400 from a validated endpoint carries only the title; the reason is in `errors`.
        if (fields.length) message = `${message} ${fields.join(' ')}`;
      } else if (typeof error.error === 'string') {
        message = error.error;
      }

      console.error(`[HTTP ${error.status}] ${message}`);
      return throwError(() => new Error(message));
    })
  );
};