import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { InstrumentsComponent } from './instruments.component';
import { instrumentFixture, providerFixture, quoteFixture } from '../../core/market-fixtures';
import { errorInterceptor } from '../../core/interceptors/error.interceptor';

describe('InstrumentsComponent', () => {
  let component: InstrumentsComponent;
  let fixture: ComponentFixture<InstrumentsComponent>;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [InstrumentsComponent],
      providers: [
        // The app registers the interceptor globally; the create-error test needs it too.
        provideHttpClient(withXhr(), withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        provideRouter([]),
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(InstrumentsComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  // The page also reads the provider registry, to name the Provider column.
  const loadInstruments = (instruments: ReturnType<typeof instrumentFixture>[]) => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/instruments`).flush(instruments);
    httpMock.expectOne(`${base}/api/market/providers`).flush([providerFixture()]);
  };

  it('loads instruments and shows them all unfiltered', () => {
    const instruments = [
      instrumentFixture(),
      instrumentFixture({
        id: 'b',
        symbol: 'MC.PA',
        kind: 'stock',
        continent: 'Europe',
        country: 'FR',
      }),
    ];
    loadInstruments(instruments);
    expect(component.filtered().length).toBe(2);
  });

  it('kind filter narrows the table', () => {
    loadInstruments([
      instrumentFixture({ kind: 'index' }),
      instrumentFixture({ id: 'b', symbol: 'MC.PA', kind: 'stock' }),
    ]);

    component.kindFilter = 'stock';
    component.applyFilters();
    expect(component.filtered().map((i) => i.symbol)).toEqual(['MC.PA']);
  });

  it('toggleEnabled PUTs with the new enabled flag', () => {
    const instrument = instrumentFixture();
    loadInstruments([instrument]);

    component.toggleEnabled(instrument, false);
    const req = httpMock.expectOne(`${base}/api/market/instruments/${instrument.id}`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body.enabled).toBe(false);
    expect(req.request.body.symbol).toBe(instrument.symbol);
    req.flush({ ...instrument, enabled: false });

    expect(component.instruments()[0].enabled).toBe(false);
  });

  it('testFetch records the quote result per instrument', () => {
    const instrument = instrumentFixture();
    loadInstruments([instrument]);

    component.testFetch(instrument);
    const req = httpMock.expectOne(`${base}/api/market/instruments/${instrument.id}/test`);
    expect(req.request.method).toBe('POST');
    req.flush(quoteFixture({ close: 6050.5, provider: 'eodhd' }));

    expect(component.testResults()[instrument.id]).toContain('6050.5');
  });

  it('testFetch records FAILED on error', () => {
    const instrument = instrumentFixture();
    loadInstruments([instrument]);

    component.testFetch(instrument);
    httpMock
      .expectOne(`${base}/api/market/instruments/${instrument.id}/test`)
      .flush({ message: 'boom' }, { status: 502, statusText: 'Bad Gateway' });

    expect(component.testResults()[instrument.id]).toBe('FAILED');
  });

  it('create is blocked until symbol, name and provider are set', () => {
    loadInstruments([]);
    expect(component.canCreate()).toBe(false);

    component.patch({ symbol: 'MC.PA' });
    expect(component.canCreate()).toBe(false);

    component.patch({ name: 'LVMH', providerId: 'p1' });
    expect(component.canCreate()).toBe(true);
  });

  it('create POSTs the draft and reloads the list', () => {
    const provider = providerFixture();
    loadInstruments([]);

    component.patch({ symbol: ' mc.pa ', name: ' LVMH ', country: 'fr', providerId: provider.id });
    component.create();

    const req = httpMock.expectOne(`${base}/api/market/instruments`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({
      symbol: 'MC.PA',
      name: 'LVMH',
      kind: 'stock',
      continent: null,
      country: 'FR',
      currency: null,
      providerId: provider.id,
      fetchFrequency: 'daily',
      enabled: true,
    });
    req.flush(instrumentFixture());

    // The reload fires both reads again.
    httpMock.expectOne(`${base}/api/market/instruments`).flush([]);
    httpMock.expectOne(`${base}/api/market/providers`).flush([provider]);

    expect(component.adding()).toBe(false);
    expect(component.creating()).toBe(false);
  });

  it('create surfaces the API error instead of closing the form', () => {
    loadInstruments([]);
    component.toggleAdding();
    component.patch({ symbol: 'MC.PA', name: 'LVMH', providerId: 'p1' });
    component.create();

    httpMock
      .expectOne(`${base}/api/market/instruments`)
      .flush(
        { title: 'One or more validation errors occurred.' },
        { status: 400, statusText: 'Bad Request' },
      );

    expect(component.adding()).toBe(true);
    expect(component.error()).toContain('validation errors');
  });

  it('delete is armed by the first click and only sent by the second', () => {
    const instrument = instrumentFixture();
    loadInstruments([instrument]);

    // Arming is template state: the confirm button only exists once confirming() names the row.
    component.confirming.set(instrument.id);
    expect(component.confirming()).toBe(instrument.id);

    component.remove(instrument);
    const req = httpMock.expectOne(`${base}/api/market/instruments/${instrument.id}`);
    expect(req.request.method).toBe('DELETE');
    req.flush(null, { status: 204, statusText: 'No Content' });

    // the reload fires both reads again
    httpMock.expectOne(`${base}/api/market/instruments`).flush([]);
    httpMock.expectOne(`${base}/api/market/providers`).flush([providerFixture()]);
    expect(component.confirming()).toBeNull();
  });

  it('a refused delete keeps the row and shows why', () => {
    const instrument = instrumentFixture();
    loadInstruments([instrument]);

    component.remove(instrument);
    httpMock
      .expectOne(`${base}/api/market/instruments/${instrument.id}`)
      .flush(
        {
          detail: `Instrument ${instrument.id} has 42 collected quote(s). Disable it instead of deleting it.`,
        },
        { status: 400, statusText: 'Bad Request' },
      );

    expect(component.error()).toContain('42 collected quote(s)');
    expect(component.instruments().length).toBe(1);
  });
});
