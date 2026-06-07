describe('Article Detail Page', () => {
  const fakeArticle = {
    id: '42',
    title: 'NetJournal Sprint 4 Complete',
    content: 'Sprint 4 delivered full stack frontend and backend hardening.',
    url: 'http://example.com/sprint4',
    sourceName: 'Internal Blog',
    sourceType: 'rss',
    publishedAt: '2026-06-07T00:00:00Z',
    collectedAt: '2026-06-07T01:00:00Z',
    status: 'indexed',
    metadata: {},
    companies: ['NetJournal'],
    persons: ['Bacem BADIS'],
    countries: ['Tunisia'],
    cities: ['La Marsa'],
    events: ['Sprint Review'],
    tags: ['sprint', 'angular', 'dotnet'],
  };

  beforeEach(() => {
    cy.intercept('GET', '**/api/articles/42', {
      statusCode: 200,
      body: fakeArticle,
    }).as('getArticle');
  });

  it('should navigate to article detail and show content', () => {
    cy.visit('/article/42');
    cy.wait('@getArticle');
    cy.contains('NetJournal Sprint 4 Complete').should('be.visible');
    cy.contains('Sprint 4 delivered full stack').should('be.visible');
  });

  it('should show source name and date', () => {
    cy.visit('/article/42');
    cy.wait('@getArticle');
    cy.contains('Internal Blog').should('be.visible');
    cy.contains('OpenSearch 3.0 Performance').should('not.be.visible');
  });

  it('should have external link to source', () => {
    cy.visit('/article/42');
    cy.wait('@getArticle');
    cy.get('a.external-link').should('have.attr', 'href', 'http://example.com/sprint4');
    cy.get('a.external-link').should('have.attr', 'target', '_blank');
  });

  it('should show metadata chips', () => {
    cy.visit('/article/42');
    cy.wait('@getArticle');
    cy.contains('Companies').should('be.visible');
    cy.contains('NetJournal').should('be.visible');
    cy.contains('Persons').should('be.visible');
    cy.contains('Bacem BADIS').should('be.visible');
  });

  it('should have back button that navigates to search', () => {
    cy.visit('/article/42');
    cy.wait('@getArticle');
    cy.contains('Back to search').should('be.visible').click();
    cy.url().should('include', '/search');
  });
});
