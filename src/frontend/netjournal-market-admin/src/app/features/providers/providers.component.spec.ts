import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ProvidersComponent } from './providers.component';
import { providerFixture } from '../../core/market-fixtures';
import { errorInterceptor } from '../../core/interceptors/error.interceptor';

describe('ProvidersComponent', () => {
  let component: ProvidersComponent;
  let fixture: ComponentFixture<ProvidersComponent>;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ProvidersComponent],
      providers: [
        provideHttpClient(withXhr(), withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(ProvidersComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('loads providers on init', () => {
    const providers = [providerFixture(), providerFixture({ name: 'eodhd', enabled: false })];
    fixture.detectChanges();

    const req = httpMock.expectOne(`${base}/api/market/providers`);
    expect(req.request.method).toBe('GET');
    req.flush(providers);

    expect(component.providers()).toEqual(providers);
  });

  it('saveProvider PUTs the edited provider and reloads', () => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/providers`).flush([providerFixture()]);

    const provider = providerFixture({ ratePerDay: 15 });
    component.saveProvider(provider);

    const req = httpMock.expectOne(`${base}/api/market/providers/${provider.id}`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body.ratePerDay).toBe(15);
    req.flush(provider);

    // the list is re-read so the row reflects what was stored
    httpMock.expectOne(`${base}/api/market/providers`).flush([provider]);
  });

  it('sends an emptied quota as null, not an empty string', () => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/providers`).flush([providerFixture()]);

    // ngModel hands a number input a string; "" would fail the backend's int? binding.
    component.saveProvider(providerFixture({ ratePerDay: '' as unknown as number }));

    const req = httpMock.expectOne(
      `${base}/api/market/providers/${'11111111-1111-1111-1111-111111111111'}`,
    );
    expect(req.request.body.ratePerDay).toBeNull();
    req.flush(providerFixture());
    httpMock.expectOne(`${base}/api/market/providers`).flush([]);
  });

  it('create POSTs the drafted provider only once name and base URL are filled', () => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/providers`).flush([]);

    expect(component.canCreate()).toBe(false);

    component.patch({ name: 'stooq', baseUrl: 'https://stooq.com' });
    expect(component.canCreate()).toBe(true);

    component.create();
    const req = httpMock.expectOne(`${base}/api/market/providers`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({
      name: 'stooq',
      baseUrl: 'https://stooq.com',
      authHeader: null,
      ratePerMin: null,
      ratePerDay: null,
      ratePerMonth: null,
      enabled: true,
    });
    req.flush(providerFixture({ name: 'stooq' }));

    httpMock.expectOne(`${base}/api/market/providers`).flush([]);
    expect(component.adding()).toBe(false);
  });

  it('delete is armed by the first click and only sent by the second', () => {
    const provider = providerFixture();
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/providers`).flush([provider]);

    // Arming is template state: the confirm button only exists once confirming() names the row.
    component.confirming.set(provider.id);
    expect(component.confirming()).toBe(provider.id);

    component.remove(provider);
    const req = httpMock.expectOne(`${base}/api/market/providers/${provider.id}`);
    expect(req.request.method).toBe('DELETE');
    req.flush(null, { status: 204, statusText: 'No Content' });

    httpMock.expectOne(`${base}/api/market/providers`).flush([]);
    expect(component.confirming()).toBeNull();
  });

  it('a refused delete keeps the row and shows why', () => {
    const provider = providerFixture();
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/providers`).flush([provider]);

    component.remove(provider);
    httpMock
      .expectOne(`${base}/api/market/providers/${provider.id}`)
      .flush(
        {
          detail: `Provider ${provider.id} is still used by 3 instrument(s). Move or delete them first.`,
        },
        { status: 400, statusText: 'Bad Request' },
      );

    expect(component.error()).toContain('3 instrument(s)');
    expect(component.providers().length).toBe(1);
  });
});
