describe('Article Detail Page', () => {
  const articleId = '00000000-0000-0000-0000-000000000042';
  const fakeArticle = {
    id: articleId,
    title: 'NetJournal Sprint 4 Complete',
    content: 'Sprint 4 delivered full stack frontend and backend hardening.',
    url: 'http://example.com/sprint4',
    sourceName: 'Internal Blog',
    sourceType: 'rss',
    publishedAt: '2026-06-07T00:00:00Z',
    collectedAt: '2026-06-07T01:00:00Z',
    status: 'indexed',
    metadata: {
      Companies: ['NetJournal'],
      Persons: ['Bacem BADIS'],
      Countries: ['Tunisia'],
      Cities: ['La Marsa'],
      Events: ['Sprint Review'],
      Tags: ['sprint', 'angular', 'dotnet'],
    },
    createdAt: '2026-06-07T01:00:00Z',
    updatedAt: '2026-06-07T01:00:00Z',
  };

  beforeEach(() => {
    cy.intercept({ method: 'GET', pathname: `/api/articles/${articleId}` }, {
      statusCode: 200,
      body: fakeArticle,
    }).as('getArticle');
  });

  it('should navigate to article detail and show content', () => {
    cy.visit(`/article/${articleId}`);
    cy.wait('@getArticle').its('request.url').should('include', `/api/articles/${articleId}`);
    cy.contains('NetJournal Sprint 4 Complete').should('be.visible');
    cy.contains('Sprint 4 delivered full stack').should('be.visible');
  });

  it('should show source name and date', () => {
    cy.visit(`/article/${articleId}`);
    cy.wait('@getArticle').its('request.url').should('include', `/api/articles/${articleId}`);
    cy.get('.article-meta').within(() => {
      cy.contains('Internal Blog').should('be.visible');
      cy.get('span').eq(1).should('not.be.empty');
      cy.contains('rss').should('be.visible');
    });
  });

  it('should have external link to source', () => {
    cy.visit(`/article/${articleId}`);
    cy.wait('@getArticle').its('request.url').should('include', `/api/articles/${articleId}`);
    cy.get('a.external-link').should('have.attr', 'href', 'http://example.com/sprint4');
    cy.get('a.external-link').should('have.attr', 'target', '_blank');
  });

  it('should show metadata chips', () => {
    cy.visit(`/article/${articleId}`);
    cy.wait('@getArticle').its('request.url').should('include', `/api/articles/${articleId}`);
    cy.contains('Companies').should('be.visible');
    cy.contains('NetJournal').should('be.visible');
    cy.contains('Persons').should('be.visible');
    cy.contains('Bacem BADIS').should('be.visible');
  });

  it('should have back button that navigates to search', () => {
    cy.visit(`/article/${articleId}`);
    cy.wait('@getArticle').its('request.url').should('include', `/api/articles/${articleId}`);
    cy.contains('Back to search').should('be.visible').click();
    cy.url().should('include', '/search');
  });
});
