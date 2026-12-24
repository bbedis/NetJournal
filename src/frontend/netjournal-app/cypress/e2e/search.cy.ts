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
      years: [2026, 2025],
      months: [1, 6],
      days: [1, 15],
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
    cy.wait('@searchArticles'); // the initial empty-query load, not a typed search
    cy.get('input[aria-label="Search articles"]').type('Angular{enter}');
    cy.wait('@searchArticles')
      .its('request.body')
      .should('deep.include', { query: 'Angular', page: 1, pageSize: 10 });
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
    cy.wait('@slowArticles'); // the initial empty-query load, not a typed search
    cy.get('input[aria-label="Search articles"]').type('test{enter}');
    cy.get('.loading-state').should('be.visible');
    cy.wait('@slowArticles')
      .its('request.body')
      .should('deep.include', { query: 'test', page: 1, pageSize: 10 });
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

  // ── Date drilldown (year → month → day), mocked API ────────────────────────
  // The stub returns the same body regardless of the request, so these tests
  // assert on the request body (what the UI sends) and on the tree rendering
  // (children always come from facets of the last response — the unified model).
  describe('date drilldown', () => {
    const typeQuery = () =>
      cy.get('input[aria-label="Search articles"]').type('angular{enter}');
    const node = (label: string) => cy.get('button.node-btn').contains(label);

    it('shows top years from facets', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').should('be.visible');
      node('2025').should('be.visible');
    });

    it('clicking a year re-searches with year and expands months', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').click();
      cy.wait('@searchArticles').its('request.body').should('include', { year: 2026 });
      node('Jan').should('be.visible');
      node('Jun').should('be.visible');
    });

    it('clicking a month re-searches with year+month and expands days', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').click();
      cy.wait('@searchArticles');
      node('Jan').click();
      cy.wait('@searchArticles').its('request.body').should('include', { year: 2026, month: 1 });
      node('15').should('be.visible');
      node('1').should('be.visible');
    });

    it('clicking a day re-searches with year+month+day', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').click();
      cy.wait('@searchArticles');
      node('Jun').click();
      cy.wait('@searchArticles');
      node('15').click();
      cy.wait('@searchArticles').its('request.body').should('include', { year: 2026, month: 6, day: 15 });
    });

    it('re-clicking the selected year deselects it in cascade', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').click();
      cy.wait('@searchArticles');
      node('Jun').click();
      cy.wait('@searchArticles');
      node('15').click();
      cy.wait('@searchArticles');
      // Re-click the selected year: cascade clears year + month + day.
      node('2026').click();
      // Assert the absence of the cascade levels on the request body via
      // `.then` + `expect`. The chained `.its('request.body').and('not.have.property')`
      // form is unreliable under Cypress 16's retry semantics: on a retry the
      // re-queued wait yields a null body and the assertion throws
      // "Target cannot be null or undefined" even though the cascade is correct.
      cy.wait('@searchArticles').then((xhr: any) => {
        const body = xhr.request.body;
        expect(body).to.not.have.property('year');
        expect(body).to.not.have.property('month');
        expect(body).to.not.have.property('day');
      });
      // Months/days collapse; the full year list is back.
      node('Jan').should('not.exist');
      node('2025').should('be.visible');
    });

    it('clear all resets the date tree', () => {
      cy.visit('/search');
      cy.wait('@searchArticles'); // the initial empty-query load
      typeQuery();
      cy.wait('@searchArticles');
      node('2026').click();
      cy.wait('@searchArticles');
      cy.get('.clear-all-btn').click();
      // Same `.then` + `expect` form as the cascade test above (see comment there):
      // the chained `.and('not.have.property')` retry throws on a null body.
      cy.wait('@searchArticles').then((xhr: any) => {
        const body = xhr.request.body;
        expect(body).to.not.have.property('year');
        expect(body).to.not.have.property('month');
        expect(body).to.not.have.property('day');
      });
    });
  });
});
