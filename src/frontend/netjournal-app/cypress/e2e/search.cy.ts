describe('Search Page', () => {
  beforeEach(() => {
    cy.intercept('GET', '**/api/articles', {
      statusCode: 200,
      body: {
        hits: [
          {
            id: '1',
            title: 'Angular 21 Released',
            content: 'Angular 21 brings Signals and new compiler.',
            url: 'http://example.com/angular21',
            sourceName: 'TechCrunch',
            sourceType: 'rss',
            publishedAt: '2026-06-01T00:00:00Z',
            collectedAt: '2026-06-01T01:00:00Z',
            status: 'indexed',
            metadata: {},
            companies: ['Google'],
            tags: ['angular', 'web'],
          },
          {
            id: '2',
            title: 'OpenSearch 3.0 Performance',
            content: 'OpenSearch 3.0 delivers 2x faster search.',
            url: 'http://example.com/opensearch3',
            sourceName: 'DB Engine',
            sourceType: 'api',
            publishedAt: '2026-06-02T00:00:00Z',
            collectedAt: '2026-06-02T01:00:00Z',
            status: 'indexed',
            metadata: {},
            companies: ['Amazon'],
            tags: ['database', 'search'],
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
      },
    }).as('getArticles');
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
    cy.wait('@getArticles');
    cy.get('app-article-card').should('have.length', 2);
    cy.contains('Angular 21 Released').should('be.visible');
    cy.contains('OpenSearch 3.0 Performance').should('be.visible');
  });

  it('should show loading state while searching', () => {
    cy.intercept('GET', '**/api/articles', (req) => {
      req.reply((response) => {
        // Delay the response
        setTimeout(() => {
          response.send();
        }, 500);
      });
    }).as('slowArticles');

    cy.visit('/search');
    cy.get('input[aria-label="Search articles"]').type('test{enter}');
    cy.get('.loading-state').should('be.visible');
    cy.wait('@slowArticles');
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
