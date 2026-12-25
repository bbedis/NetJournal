import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { DashboardComponent } from './dashboard.component';
import {
  providerFixture,
  instrumentFixture,
  runFixture,
  articleFixture,
} from '../../core/market-fixtures';

describe('DashboardComponent', () => {
  let component: DashboardComponent;
  let fixture: ComponentFixture<DashboardComponent>;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [DashboardComponent],
      // The template carries routerLink to the decision rows; the router must exist for it.
      providers: [provideHttpClient(withXhr()), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();

    fixture = TestBed.createComponent(DashboardComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('counts providers, instruments and sums quotes written from runs', () => {
    fixture.detectChanges();

    httpMock
      .expectOne(`${base}/api/market/providers`)
      .flush([providerFixture(), providerFixture({ id: 'b' })]);
    httpMock.expectOne(`${base}/api/market/instruments`).flush([instrumentFixture()]);
    httpMock
      .expectOne(`${base}/api/market/runs`)
      .flush([runFixture({ quotesWritten: 24 }), runFixture({ id: 'b', quotesWritten: 3 })]);
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.providerCount()).toBe(2);
    expect(component.instrumentCount()).toBe(1);
    expect(component.runCount()).toBe(2);
    expect(component.quoteCount()).toBe(27);
  });

  it('lists only the open drafts for the decision panel', () => {
    fixture.detectChanges();

    httpMock.expectOne(`${base}/api/market/providers`).flush([]);
    httpMock.expectOne(`${base}/api/market/instruments`).flush([]);
    httpMock.expectOne(`${base}/api/market/runs`).flush([]);
    httpMock
      .expectOne(`${base}/api/market/articles`)
      .flush([
        articleFixture(),
        articleFixture({ id: 'b', status: 'published' }),
        articleFixture({ id: 'c', status: 'rejected' }),
      ]);

    expect(component.drafts().map((a) => a.id)).toEqual(['55555555-5555-5555-5555-555555555555']);
  });

  it('reports the newest run first whatever order the API returned', () => {
    fixture.detectChanges();

    httpMock.expectOne(`${base}/api/market/providers`).flush([]);
    httpMock.expectOne(`${base}/api/market/instruments`).flush([]);
    httpMock
      .expectOne(`${base}/api/market/runs`)
      .flush([
        runFixture({ startedAt: '2026-12-16T06:00:00Z' }),
        runFixture({ id: 'b', startedAt: '2026-12-18T06:00:00Z' }),
      ]);
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.lastRun()?.startedAt).toBe('2026-12-18T06:00:00Z');
  });
});
