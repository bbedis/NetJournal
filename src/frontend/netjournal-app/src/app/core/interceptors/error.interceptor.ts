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
      return throwError(() => new Error(message));
    })
  );
};
