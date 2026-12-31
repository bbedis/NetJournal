import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { signal } from '@angular/core';
import { vi, type Mock } from 'vitest';
import {
  ArticleEditDialogComponent,
  type ArticleEditData,
} from './article-edit-dialog.component';
import { articleFixture } from '../../core/market-fixtures';

const HTML_BODY =
  '<h1>NVIDIA clôt à 137,77 USD</h1>\n<h2>Ce qui a bougé</h2>\n<p>Le titre a progressé.</p>';

describe('ArticleEditDialogComponent', () => {
  let component: ArticleEditDialogComponent;
  let httpMock: HttpTestingController;
  let close: Mock;
  const base = 'http://localhost:5001';

  const en = articleFixture({ language: 'en' });
  const fr = articleFixture({ id: 'fr-id', language: 'fr', title: 'Pétrole en baisse' });

  const data: ArticleEditData = {
    topicKey: 'BZ.F:2026-12-17',
    sessionDate: '2026-12-17',
    movePct: -2.3,
    articles: [en, fr],
  };

  beforeEach(async () => {
    close = vi.fn();

    await TestBed.configureTestingModule({
      imports: [ArticleEditDialogComponent],
      providers: [
        provideHttpClient(withXhr()),
        provideHttpClientTesting(),
        { provide: MatDialogRef, useValue: { close } },
        { provide: MAT_DIALOG_DATA, useValue: data },
      ],
    }).compileComponents();

    const fixture: ComponentFixture<ArticleEditDialogComponent> =
      TestBed.createComponent(ArticleEditDialogComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('holds one editable copy per language', () => {
    expect(component.drafts().map((d) => d.article.language)).toEqual(['en', 'fr']);
    expect(component.drafts()[0].title()).toBe(en.title);
    expect(component.drafts()[1].title()).toBe('Pétrole en baisse');
    expect(component.dirty()).toBe(false);
  });

  it('a markdown body keeps the source editor and the markdown preview', () => {
    const draft = component.drafts()[0];

    expect(draft.isHtml).toBe(false);
    expect(component.previewOf(draft)).toContain('<strong>CHAPEAU</strong>');
  });

  it('an HTML body keeps its markup and skips the markdown renderer', () => {
    // A body opening with a tag is HTML, so the preview must return it untouched.
    const html = articleFixture({ body: HTML_BODY });
    const draft = {
      article: html,
      title: signal(html.title),
      body: signal(HTML_BODY),
      isHtml: true,
    };

    expect(component.previewOf(draft)).toBe(HTML_BODY);
  });

  it('editing one language leaves the other untouched', () => {
    component.drafts()[0].title.set('Retitled EN');

    expect(component.dirty()).toBe(true);
    expect(component.drafts()[1].title()).toBe('Pétrole en baisse');
  });

  it('save PUTs only the languages that changed, then closes as saved', () => {
    component.drafts()[0].title.set('Retitled');
    component.drafts()[0].body.set('**New** body');
    expect(component.dirty()).toBe(true);

    component.save();

    const first = httpMock.expectOne(`${base}/api/market/articles/${en.id}`);
    expect(first.request.method).toBe('PUT');
    expect(first.request.body).toEqual({ title: 'Retitled', body: '**New** body' });
    first.flush({ ...en, title: 'Retitled', body: '**New** body' });

    // The FR copy was not touched, so it is not sent.
    httpMock.expectNone(`${base}/api/market/articles/${fr.id}`);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('save PUTs both languages when both changed', () => {
    component.drafts()[0].title.set('Retitled EN');
    component.drafts()[1].title.set('ReTitre FR');

    component.save();

    httpMock.expectOne(`${base}/api/market/articles/${en.id}`).flush(en);
    httpMock.expectOne(`${base}/api/market/articles/${fr.id}`).flush(fr);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('save keeps the dialog open and shows the error when the API rejects it', () => {
    component.drafts()[0].body.set('broken');
    component.save();

    httpMock
      .expectOne(`${base}/api/market/articles/${en.id}`)
      .flush({ detail: 'Body is required.' }, { status: 400, statusText: 'Bad Request' });

    expect(close).not.toHaveBeenCalled();
    expect(component.saving()).toBe(false);
    expect(component.error()).toBeTruthy();
  });

  it('save does nothing when nothing changed', () => {
    component.save();

    expect(component.saving()).toBe(false);
    httpMock.expectNone((req) => req.method === 'PUT');
  });
});