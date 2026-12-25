import { Component, ChangeDetectionStrategy } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HeaderComponent } from './header.component';

// The header used to be hand-copied per feature; these two guards exist so the copy cannot
// drift back: the brand must navigate home, and page controls must land inside the toolbar.
@Component({
  imports: [HeaderComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `<app-header><span class="probe">projected</span></app-header>`,
})
class HostComponent {}

describe('HeaderComponent', () => {
  it('makes the brand a link to the home page', async () => {
    await TestBed.configureTestingModule({
      imports: [HeaderComponent],
      providers: [provideRouter([{ path: 'search', children: [] }])],
    }).compileComponents();

    const fixture = TestBed.createComponent(HeaderComponent);
    fixture.detectChanges();

    const brand = fixture.nativeElement.querySelector('a.brand') as HTMLAnchorElement;
    expect(brand).withContext('the logo must be a link, not a plain span').not.toBeNull();
    expect(brand.getAttribute('href')).withContext('logo navigates to the home page').toBe('/search');
  });

  it('projects page controls into the toolbar', async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [HostComponent],
      providers: [provideRouter([])],
    }).compileComponents();

    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();

    const probe = fixture.nativeElement.querySelector('mat-toolbar .probe');
    expect(probe).withContext('projected content belongs inside the toolbar').not.toBeNull();
  });
});