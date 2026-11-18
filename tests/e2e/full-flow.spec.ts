import { test, expect } from '@playwright/test';

// ─────────────────────────────────────────────────────────────────────────────
// Full production simulation — NO seed, NO mocks.
//
// The real pipeline runs under this spec:
//   Collector -> RabbitMQ -> Annotator (real LLM) -> OpenSearch -> Search API -> UI
//
// The readiness gate polls the Search API until the REAL pipeline has produced,
// annotated and indexed >=1 article for GATE_QUERY. It is intentionally live-strict
// (see memory e2e-full-production-simulation): a broken link in the chain — broker,
// LLM, indexer — surfaces here, not as a silent pass.
//
// When the LLM is unreachable the Annotator now marks the article `failed` (not indexed,
// not empty-metadata) so the retry worker can re-annotate it later. The gate therefore still
// asserts at least one non-empty facet: a down/degraded LLM yields no enriched GATE_QUERY
// article, so the readiness poll times out and the e2e fails instead of passing on hollow data.
//
// E2E_GATE_QUERY is env-configurable so the same spec can target any facet; the only
// wired run is the full production sim (default): GATE_QUERY="Business", fed by the live
// pipeline. (The former fast seed smoke, docker-compose.e2e.yml + fixtures, was removed —
// E2E-Full is the single pre-deploy gate.)
// ─────────────────────────────────────────────────────────────────────────────

const SEARCH_API = process.env.SEARCH_API_URL || 'http://localhost:5000';
const GATE_QUERY = process.env.E2E_GATE_QUERY || 'Business';
// The LLM pipeline is serial + slow; give the gate a long budget (default 15 min).
const GATE_TIMEOUT_MS = Number(process.env.E2E_GATE_TIMEOUT_MS || 15 * 60_000);
const POLL_MS = 5_000;

test.describe('NetJournal E2E — full production simulation', () => {
  test.setTimeout(GATE_TIMEOUT_MS + 60_000);

  // ── Health: the Search API is alive and speaking ──
  test('Search API is reachable and returns root message', async ({ request }) => {
    const res = await request.get(`${SEARCH_API}/`);
    expect(res.ok()).toBe(true);
    expect(await res.text()).toContain('NetJournal Search API');
  });

  // ── Readiness gate: the pipeline collected + annotated + indexed >=1 GATE_QUERY
  //     article AND the LLM enriched it (>=1 non-empty facet). Polls until both hold. ──
  test(`pipeline is live: ${GATE_QUERY} article indexed with LLM-enriched facets`, async ({ request }) => {
    const deadline = Date.now() + GATE_TIMEOUT_MS;
    let last = '';

    while (Date.now() < deadline) {
      const res = await request.post(`${SEARCH_API}/api/articles/search`, {
        data: { query: GATE_QUERY, page: 1, pageSize: 20 },
      });

      if (res.ok()) {
        const body = await res.json();
        const total = body.total ?? 0;
        if (total > 0) {
          const facets: Record<string, string[]> = body.facets || {};
          const enriched = [
            facets.companies,
            facets.persons,
            facets.countries,
            facets.cities,
            facets.events,
            facets.tags,
          ].some((f) => Array.isArray(f) && f.length > 0);

          if (enriched) return; // pipeline live AND LLM enriched — gate satisfied
          last = `total=${total} but all facets empty — LLM silently degraded?`;
        } else {
          last = 'total=0 — pipeline has not produced a matching article yet';
        }
      } else {
        last = `Search API HTTP ${res.status()}`;
      }

      await new Promise((r) => setTimeout(r, POLL_MS));
    }

    throw new Error(`readiness gate timed out after ${GATE_TIMEOUT_MS}ms. last state: ${last}`);
  });

  // ── UI: search -> results -> detail, driven by the live data ──
  test(`UI: search "${GATE_QUERY}" -> results -> article detail`, async ({ page }) => {
    await page.goto('/search');
    await page.getByLabel('Search articles').fill(GATE_QUERY);
    await page.getByLabel('Search articles').press('Enter');

    const articleCards = page.locator('app-article-card');
    await expect(articleCards.first()).toBeVisible({ timeout: 30_000 });
    await expect(page.locator('.results-count')).toBeVisible();

    // Open the first result into its detail page.
    await articleCards.first().click();
    await expect(page).toHaveURL(/article\//);

    // Detail chrome + external link.
    await expect(page.locator('.article-meta')).toBeVisible({ timeout: 10_000 });
    const externalLink = page.locator('a.external-link');
    await expect(externalLink).toBeVisible();
    await expect(externalLink).toHaveAttribute('target', '_blank');

    // Back returns to the search view.
    await page.getByText('Back to search').click();
    await expect(page).toHaveURL(/search/);
  });

  // ── Filtering: clicking a facet chip re-queries the backend and narrows results ──
  // Gated on live data: the readiness gate above only passes once the pipeline has
  // produced + LLM-enriched a GATE_QUERY article, so a real facet chip exists here.
  test(`UI: facet filter narrows results for "${GATE_QUERY}"`, async ({ page }) => {
    await page.goto('/search');
    await page.getByLabel('Search articles').fill(GATE_QUERY);
    await page.getByLabel('Search articles').press('Enter');

    // Precondition: a live result set AND at least one clickable facet chip.
    await expect(page.locator('app-article-card').first()).toBeVisible({ timeout: 30_000 });
    const chip = page.locator('app-search-filters .filter-chip').first();
    await expect(chip).toBeVisible({ timeout: 10_000 });
    // The chip renders the bare facet value (search-filters.component.html: `{{ value }}`),
    // so its text is exactly the value the re-query must carry.
    const chipValue = (await chip.textContent())?.trim() ?? '';

    const count = page.locator('.results-count');
    const num = (s: string) => Number(s.replace(/[^\d]/g, '')) || 0;
    const before = num((await count.textContent())?.trim() ?? '');

    // The chip click must trigger a backend re-query (the facet-filter effect). Wait for
    // that POST to complete so the count read below reflects the post-filter state — this
    // proves the re-query happened INDEPENDENTLY of the result count.
    const requery = page.waitForResponse(
      (r) => r.request().method() === 'POST' && r.url().includes('/api/articles/search'),
    );
    await chip.click();
    const res = await requery;
    expect(res.ok()).toBe(true);

    // Prove the filter is actually APPLIED: the clicked value must appear in the re-query
    // body's facet arrays. This is the real, dataset-independent proof the chip wired a
    // backend filter — a no-op filter would re-query but send no facet and fail here.
    const body = res.request().postDataJSON() as Record<string, unknown>;
    const sentFacets = ['companies', 'persons', 'countries', 'cities', 'events', 'tags']
      .map((f) => (body[f] as string[] | undefined) ?? [])
      .flat();
    expect(sentFacets, `clicked facet "${chipValue}" was not sent in the re-query body`).toContain(chipValue);

    // The click registers as an active chip regardless of how many results exist.
    await expect(chip).toHaveClass(/active/);

    const after = num((await count.textContent())?.trim() ?? '');
    // A facet filter can only hold or narrow the result set, never widen it. We assert
    // no-widen rather than a strict narrow: with a small live dataset two articles can
    // share the first facet value, so 2 -> 2 is a valid (non-broken) outcome and a strict
    // "must drop" would be a flaky, dataset-dependent over-assertion.
    expect(after, `count widened: ${before} -> ${after}`).toBeLessThanOrEqual(before);
  });

  // ── UI: an unknown query shows the empty state ──
  test('UI: unknown query shows no-results state', async ({ page }) => {
    await page.goto('/search');
    await page.getByLabel('Search articles').fill('zzq-nonexistent-query-918273');
    await page.getByLabel('Search articles').press('Enter');

    // .empty-state is the container; its child <h3> also reads "No results found", so the
    // combined locator matched two nodes and tripped strict mode. Target the container alone.
    await expect(page.locator('.empty-state')).toBeVisible({ timeout: 10_000 });
  });

  // ── Date drilldown: year → month → day over the live, LLM-enriched data ──
  // Data-driven (zero hard-coded year) and live-strict: a null publishedAt on the
  // gate hit fails explicitly rather than hollow-passing (see the readiness gate).
  test(`UI/API: date drilldown from live "${GATE_QUERY}" article`, async ({ request }) => {
    // 1. Take the FIRST real hit of the gate query and derive its UTC year.
    const res = await request.post(`${SEARCH_API}/api/articles/search`, {
      data: { query: GATE_QUERY, page: 1, pageSize: 20 },
    });
    expect(res.ok()).toBe(true);
    const body = await res.json();
    const hit = body.hits?.[0];
    expect(hit, `no live hits for "${GATE_QUERY}"`).toBeTruthy();
    expect(hit.publishedAt, `first hit has null publishedAt — cannot drill by date`).toBeTruthy();
    const year = Number(new Date(hit.publishedAt).getUTCFullYear());

    // 2. Drill by year: the hit survives, months facet is populated for that year.
    const yearRes = await request.post(`${SEARCH_API}/api/articles/search`, {
      data: { query: GATE_QUERY, year, page: 1, pageSize: 20 },
    });
    expect(yearRes.ok()).toBe(true);
    const yearBody = await yearRes.json();
    expect(yearBody.total).toBeGreaterThan(0);
    expect(yearBody.hits.map((h: any) => h.id)).toContain(hit.id);
    expect(
      Array.isArray(yearBody.facets.months) && yearBody.facets.months.length > 0,
      `facets.months empty for year=${year}`,
    ).toBe(true);

    // 3. Drill by year+month: total stays > 0 and the days facet is populated.
    const month = yearBody.facets.months[0];
    const monthRes = await request.post(`${SEARCH_API}/api/articles/search`, {
      data: { query: GATE_QUERY, year, month, page: 1, pageSize: 20 },
    });
    expect(monthRes.ok()).toBe(true);
    const monthBody = await monthRes.json();
    expect(monthBody.total).toBeGreaterThan(0);
    expect(
      Array.isArray(monthBody.facets.days) && monthBody.facets.days.length > 0,
      `facets.days empty for year=${year} month=${month}`,
    ).toBe(true);
  });
});
