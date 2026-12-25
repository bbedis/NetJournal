import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { HttpClient, provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { errorInterceptor, ProblemDetails } from './error.interceptor';

describe('errorInterceptor', () => {
  let httpMock: HttpTestingController;
  let consoleErrorSpy: jasmine.Spy<typeof console.error>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withXhr(), withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    consoleErrorSpy = spyOn(console, 'error');
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should pass through successful responses', () => {
    let receivedData: any = null;

    TestBed.inject(HttpClient)
      .get<any>('/test')
      .subscribe({
        next: (data) => (receivedData = data),
      });

    const req = httpMock.expectOne('/test');
    req.flush({ ok: true });

    expect(receivedData).toEqual({ ok: true });
    expect(consoleErrorSpy).not.toHaveBeenCalled();
  });

  it('should extract message from ProblemDetails error', () => {
    TestBed.inject(HttpClient)
      .get<any>('/api/market/runs')
      .subscribe({
        error: (error: Error) => {
          expect(error.message).toBe('Resource not found');
        },
      });

    const errorBody: ProblemDetails = {
      status: 404,
      detail: 'Resource not found',
      title: 'Not Found',
      instance: '/api/market/runs',
    };

    const req = httpMock.expectOne('/api/market/runs');
    req.flush(errorBody, { status: 404, statusText: 'Not Found' });
    expect(consoleErrorSpy).toHaveBeenCalled();
  });

  it('should append the per-field messages of a validation problem', () => {
    TestBed.inject(HttpClient)
      .post<any>('/api/market/instruments', {})
      .subscribe({
        error: (error: Error) => {
          expect(error.message).toBe(
            'One or more validation errors occurred. Country must be at most 2 characters.',
          );
        },
      });

    const req = httpMock.expectOne('/api/market/instruments');
    req.flush(
      {
        status: 400,
        title: 'One or more validation errors occurred.',
        instance: '/api/market/instruments',
        errors: { Country: ['Country must be at most 2 characters.'] },
      },
      { status: 400, statusText: 'Bad Request' },
    );
  });
});
