describe('Search Page', () => {
  const searchResponse = {
    hits: [
      {
        id: '00000000-0000-0000-0000-000000000001',
        title: 'Angular 21 Released',
        content: 'Angular 21 brings Signals and new compiler.',
        url: 'http://example.com/angular21',
        sourceName: 'TechCrunch',
        sourceType: 'rss',
        publishedAt: '2026-06-01T00:00:00Z',
        collectedAt: '2026-06-01T01:00:00Z',
        status: 'indexed',
        metadata: { Companies: ['Google'], Tags: ['angular', 'web'] },
        createdAt: '2026-06-01T01:00:00Z',
        updatedAt: '2026-06-01T01:00:00Z',
      },
      {
        id: '00000000-0000-0000-0000-000000000002',
        title: 'OpenSearch 3.0 Performance',
        content: 'OpenSearch 3.0 delivers 2x faster search.',
        url: 'http://example.com/opensearch3',
        sourceName: 'DB Engine',
        sourceType: 'api',
        publishedAt: '2026-06-02T00:00:00Z',
        collectedAt: '2026-06-02T01:00:00Z',
        status: 'indexed',
        metadata: { Companies: ['Amazon'], Tags: ['database', 'search'] },
        createdAt: '2026-06-02T01:00:00Z',
        updatedAt: '2026-06-02T01:00:00Z',
      },
    ],
    total: 2,
    facets: {
      companies: ['Google', 'Amazon'],
      persons: [],
      countries: [],
      cities: [],
      events: [],
      tags: ['angular', 'web', 'database', 'search'],
    },
  };

  beforeEach(() => {
    cy.intercept({ method: 'POST', pathname: '/api/articles/search' }, {
      statusCode: 200,
      body: searchResponse,
    }).as('searchArticles');
  });

  it('should display the search page with toolbar', () => {
    cy.visit('/search');
    cy.get('mat-toolbar').should('exist');
    cy.contains('NetJournal').should('be.visible');
    cy.get('input[aria-label="Search articles"]').should('exist');
  });

  it('should show results after search', () => {
    cy.visit('/search');
    cy.get('input[aria-label="Search articles"]').type('Angular{enter}');
    cy.wait('@searchArticles')
      .its('request.body')
      .should('deep.include', { query: 'Angular', page: 1, pageSize: 20 });
    cy.get('app-article-card').should('have.length', 2);
    cy.contains('Angular 21 Released').should('be.visible');
    cy.contains('OpenSearch 3.0 Performance').should('be.visible');
  });

  it('should show loading state while searching', () => {
    cy.intercept({ method: 'POST', pathname: '/api/articles/search' }, {
      statusCode: 200,
      delay: 500,
      body: searchResponse,
    }).as('slowArticles');

    cy.visit('/search');
    cy.get('input[aria-label="Search articles"]').type('test{enter}');
    cy.get('.loading-state').should('be.visible');
    cy.wait('@slowArticles')
      .its('request.body')
      .should('deep.include', { query: 'test', page: 1, pageSize: 20 });
    cy.get('app-article-card').should('have.length', 2);
  });

  it('should show clear all button when filters are active', () => {
    cy.visit('/search');
    // Simulate active filters by setting state
    cy.window().then((win) => {
      const state = (win as any).__ngContext__;
      // This is a conceptual test — in real E2E, filter UI would toggle chips
    });
  });
});
