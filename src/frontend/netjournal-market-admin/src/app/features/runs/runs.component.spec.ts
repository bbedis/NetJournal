import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { RunsComponent } from './runs.component';
import { runFixture } from '../../core/market-fixtures';

describe('RunsComponent', () => {
  let component: RunsComponent;
  let fixture: ComponentFixture<RunsComponent>;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [RunsComponent],
      providers: [provideHttpClient(withXhr()), provideHttpClientTesting()],
    }).compileComponents();

    fixture = TestBed.createComponent(RunsComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('loads runs on init', () => {
    const runs = [runFixture(), runFixture({ id: 'b', status: 'partial', quotesWritten: 3 })];
    fixture.detectChanges();

    const req = httpMock.expectOne(`${base}/api/market/runs`);
    expect(req.request.method).toBe('GET');
    req.flush(runs);

    expect(component.runs()).toEqual(runs);
  });
});
