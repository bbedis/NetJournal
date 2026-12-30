import { TestBed } from '@angular/core/testing';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { HttpRequest, HttpErrorResponse, HttpClient, provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { throwError } from 'rxjs';
import { errorInterceptor, InterceptedError, ProblemDetails } from './error.interceptor';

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

    TestBed.inject(HttpClient).get<any>('/test').subscribe({
      next: (data) => receivedData = data,
    });

    const req = httpMock.expectOne('/test');
    req.flush({ ok: true });

    expect(receivedData).toEqual({ ok: true });
    expect(consoleErrorSpy).not.toHaveBeenCalled();
  });

  it('should extract message from ProblemDetails error', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('Resource not found');
      },
    });

    const errorBody: ProblemDetails = {
      status: 404,
      detail: 'Resource not found',
      title: 'Not Found',
      instance: '/api/articles',
    };

    const req = httpMock.expectOne('/api/articles');
    req.flush(errorBody, { status: 404, statusText: 'Not Found' });
    expect(consoleErrorSpy).toHaveBeenCalled();
  });

  it('should extract title when detail is missing', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('Server Error');
      },
    });

    const errorBody: ProblemDetails = {
      status: 500,
      detail: '',
      title: 'Server Error',
      instance: '/api/articles',
    };

    const req = httpMock.expectOne('/api/articles');
    req.flush(errorBody, { status: 500, statusText: 'Internal Server Error' });
  });

  it('should handle string error body', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('Plain error string');
      },
    });

    const req = httpMock.expectOne('/api/articles');
    req.flush('Plain error string', { status: 400, statusText: 'Bad Request' });
  });

  it('should fall back to default message for unknown error shapes', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('An unexpected error occurred.');
      },
    });

    const req = httpMock.expectOne('/api/articles');
    req.flush({ random: 'data' }, { status: 500, statusText: 'Error' });
  });

  it('carries the status across so a caller can tell a 404 from a 500', () => {
    // The interceptor replaces the HttpErrorResponse with a readable Error. Without the
    // status on that Error, every caller sees one indistinguishable failure.
    //
    // The message is the fallback, not the API's: the Market API answers 404 with
    // {"message": ...} and this interceptor only reads ProblemDetails' detail/title.
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: InterceptedError) => {
        expect(error.status).toBe(404);
        expect(error.message).toBe('An unexpected error occurred.');
      },
    });

    const req = httpMock.expectOne('/api/articles');
    req.flush({ message: 'Article non trouvé.' }, { status: 404, statusText: 'Not Found' });
  });

  it('should handle browser Error object', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('Network error');
      },
    });

    const req = httpMock.expectOne('/api/articles');
    const errorResp = new HttpErrorResponse({
      error: new Error('Network error'),
      status: 0,
      statusText: 'Unknown',
    });
    req.error(errorResp.error);
  });

  it('should use fallback when error.error is null', () => {
    TestBed.inject(HttpClient).request(new HttpRequest('GET', '/api/articles')).subscribe({
      error: (error: Error) => {
        expect(error.message).toBe('An unexpected error occurred.');
      },
    });

    const req = httpMock.expectOne('/api/articles');
    const errorResp = new HttpErrorResponse({
      error: null,
      status: 500,
      statusText: 'Error',
    });
    req.error(errorResp.error);
  });
});
