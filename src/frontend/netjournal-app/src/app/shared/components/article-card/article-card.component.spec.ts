import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ArticleCardComponent } from './article-card.component';
import { Article } from '../../models/article.model';

describe('ArticleCardComponent', () => {
  let component: ArticleCardComponent;
  let fixture: ComponentFixture<ArticleCardComponent>;

  const fakeArticle: Article = {
    id: '00000000-0000-0000-0000-000000000001',
    title: 'Test Article Title',
    content: 'This is a test article content for preview purposes.',
    url: 'http://example.com/article',
    sourceName: 'TestSource',
    sourceType: 'rss',
    publishedAt: '2026-06-01T00:00:00Z',
    collectedAt: '2026-06-01T01:00:00Z',
    status: 'indexed',
    createdAt: '2026-06-01T01:00:00Z',
    updatedAt: '2026-06-01T01:00:00Z',
    metadata: { Companies: ['Apple'], Tags: ['tech', 'AI'] },
  };

  beforeEach(async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [ArticleCardComponent],
    }).compileComponents();

    fixture = TestBed.createComponent(ArticleCardComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('article', fakeArticle);
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('should display article title', () => {
    const titleEl = fixture.nativeElement.querySelector('.card-title');
    expect(titleEl?.textContent).toContain('Test Article Title');
  });

  it('should strip markup from the excerpt', () => {
    fixture.componentRef.setInput('article', {
      ...fakeArticle,
      content: '<ol><li><a href="https://example.com/a">Headline &amp; more</a></li></ol>',
    });
    fixture.detectChanges();

    expect(component.excerpt).toBe('Headline & more');
    const shown = fixture.nativeElement.querySelector('.card-content').textContent;
    expect(shown).not.toContain('<');
    expect(shown).toContain('Headline & more');
  });

  it('should leave plain-text excerpts untouched', () => {
    expect(component.excerpt).toBe('This is a test article content for preview purposes.');
  });

  it('should display source name', () => {
    const sourceEl = fixture.nativeElement.querySelector('.card-source');
    expect(sourceEl?.textContent).toContain('TestSource');
  });

  it('should include company in tags', () => {
    const tags = component.tags;
    expect(tags).toContain('Apple');
    expect(tags).toContain('tech');
    expect(tags).toContain('AI');
  });

  it('should limit tags to 4', () => {
    fixture.componentRef.setInput('article', {
      ...fakeArticle,
      metadata: { Tags: ['a', 'b', 'c', 'd', 'e'], Companies: ['f', 'g'] },
    } as Article);
    fixture.detectChanges();
    expect(component.tags.length).toBeLessThanOrEqual(4);
  });

  it('should emit select when select is triggered', () => {
    let selectEmitted = false;
    component.select.subscribe(() => { selectEmitted = true; });
    component.select.emit();
    expect(selectEmitted).toBe(true);
  });

  it('should emit view when view is triggered', () => {
    let viewEmitted = false;
    component.view.subscribe(() => { viewEmitted = true; });
    component.view.emit();
    expect(viewEmitted).toBe(true);
  });
});
