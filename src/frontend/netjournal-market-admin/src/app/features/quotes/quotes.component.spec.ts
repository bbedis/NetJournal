import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { QuotesComponent } from './quotes.component';
import { instrumentFixture, quoteFixture } from '../../core/market-fixtures';

describe('QuotesComponent', () => {
  let component: QuotesComponent;
  let fixture: ComponentFixture<QuotesComponent>;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [QuotesComponent],
      providers: [provideHttpClient(withXhr()), provideHttpClientTesting()],
    }).compileComponents();

    fixture = TestBed.createComponent(QuotesComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('picks the first instrument and loads its quotes', () => {
    const instrument = instrumentFixture();
    const quotes = [quoteFixture()];

    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/instruments`).flush([instrument]);
    // init auto-loads quotes for the first instrument
    const req = httpMock.expectOne(
      (r) => r.url === `${base}/api/market/instruments/${instrument.id}/quotes`,
    );
    expect(req.request.method).toBe('GET');
    req.flush(quotes);

    expect(component.instrumentId()).toBe(instrument.id);
    expect(component.quotes()).toEqual(quotes);
  });

  it('passes the date range when set', () => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/instruments`).flush([instrumentFixture()]);
    httpMock.expectOne((r) => r.url.includes('/quotes')).flush([]);

    component.instrumentId.set('inst-x');
    component.from = '2026-12-01';
    component.to = '2026-12-17';
    component.load();

    const req = httpMock.expectOne((r) => r.url === `${base}/api/market/instruments/inst-x/quotes`);
    expect(req.request.params.get('from')).toBe('2026-12-01');
    expect(req.request.params.get('to')).toBe('2026-12-17');
    req.flush([]);
  });
});
