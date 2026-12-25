import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { vi, type Mock } from 'vitest';
import { ArticleEditDialogComponent } from './article-edit-dialog.component';
import { articleFixture } from '../../core/market-fixtures';

const HTML_BODY =
  '<h1>NVIDIA clôt à 137,77 USD</h1>\n<h2>Ce qui a bougé</h2>\n<p>Le titre a progressé.</p>';

describe('ArticleEditDialogComponent', () => {
  let component: ArticleEditDialogComponent;
  let httpMock: HttpTestingController;
  let close: Mock;
  const data = articleFixture();
  const base = 'http://localhost:5001';

  const open = (body: string) => {
    // The injector holds this one object, so the body is swapped on it rather than
    // re-providing the token — a second provide would shadow the first.
    data.body = body;
    const fixture = TestBed.createComponent(ArticleEditDialogComponent);
    return fixture.componentInstance;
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

    component = open(data.body);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('a markdown body keeps the source editor and the markdown preview', () => {
    expect(component.isHtml()).toBe(false);
    expect(component.dirty()).toBe(false);
    expect(component.preview()).toContain('<strong>CHAPEAU</strong>');
  });

  it('an HTML body keeps its markup and skips the markdown renderer', () => {
    const html = open(HTML_BODY);

    expect(html.isHtml()).toBe(true);
    // The template is not rendered here, so this reads the two computeds directly.
    expect(html.preview()).toBe(HTML_BODY);
  });

  it('save PUTs the edited title and body, then closes as saved', () => {
    const article = articleFixture();
    component.title.set('Retitled');
    component.body.set('**New** body');
    expect(component.dirty()).toBe(true);

    component.save();
    const req = httpMock.expectOne(`${base}/api/market/articles/${article.id}`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ title: 'Retitled', body: '**New** body' });
    req.flush({ ...article, title: 'Retitled', body: '**New** body' });

    expect(close).toHaveBeenCalledWith(true);
  });

  it('save keeps the dialog open and shows the error when the API rejects it', () => {
    component.body.set('broken');
    component.save();

    httpMock
      .expectOne(`${base}/api/market/articles/${articleFixture().id}`)
      .flush({ detail: 'Body is required.' }, { status: 400, statusText: 'Bad Request' });

    expect(close).not.toHaveBeenCalled();
    expect(component.saving()).toBe(false);
    expect(component.error()).toBeTruthy();
  });
});
