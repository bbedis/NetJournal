# Date drilldown tree (year → month → day) — design

Date: 2026-11-14 · Status: **APPROVED — REV 2026-11-15** (plan: `2026-11-14-date-drilldown-plan.md`)

## REV 2026-11-15 (décision utilisateur — supersedes les sections ci-dessous)

1. **Modèle de filtrage unifié** : le range date (`year`/`month`/`day`) vit dans
   le **bool principal** (là où étaient `fromDate`/`toDate`), **pas** en
   `post_filter`. Conséquence : TOUTES les facettes reflètent l'état des
   filtres actifs — `year=2026` → `fac_years = [2026]` (plus de « persistance »
   de la liste des années) ; changer d'année = désélectionner (re-clic) puis
   sélectionner, exactement comme pour changer d'entreprise.
2. **`fromDate`/`toDate` retirés de l'API et du `SearchRepository`** (non
   utilisés par l'UI, remplacés par le drilldown). Breaking change : les
   champs envoyés sont ignorés.
3. **Chaque filtre est supprimable** : re-clic sur un nœud date sélectionné =
   désélection du niveau (parent conservé) ; chips keywords existantes ;
   « Clear all » efface date + keywords.
4. Supersedé : la table « Facet contract » (scope « base set (date-exempt) »
   + `post_filter`), l'anti-goal « Do not break the existing `fromDate/toDate`
   », la call « `fromDate/toDate` kept as a raw-range capability » et le
   « Decided K1 » (remplacé par le plein scope automatique du modèle unifié —
   les facettes keywords restent des aggs `terms` top-level, inchangées).

## Intent / why

Add a **date drilldown tree** on `publishedAt`: start from the top years, click a
year to see that year's real months, click a month to see that month's real
days, and each click fetches the articles for the selection. Every level's
options are **data-driven** from OpenSearch `date_histogram` facets, so a user
only ever drills into buckets that actually have articles. The read path stays
**OpenSearch-only**; the database (Postgres) is never touched on any read,
including the article detail page.

## Goals

- **UI — a tree, not dropdowns.** In the filters panel:
  - Level 1: **years** — top-10 of **all** articles, **descending by year
    (most recent first)**, always visible, **persists** across selection.
  - Click a year → fetch that year, **expand that year's node** to its **real
    months** (the months that actually have articles in that year, up to 12),
    **ascending** (Jan→Dec).
  - Click a month → fetch year+month, **expand that month's node** to its
    **real days** (the days that actually have articles in that year+month, up
    to 31), **ascending** (1→31).
  - Click a day → fetch year+month+day.
  - Each level click fires **a new search** carrying the selected level.
  - Parent change **resets children** (inherent in the tree: pick another year
    collapses the old month/day nodes).
- **Backend**: first-class `year` / `month` / `day` (`int?`) params, translated
  to an inclusive UTC-day range on `publishedAt`, plus three `date_histogram`
  facets with per-level scoping, sizes, and ordering.
- **Detail page unchanged**: `GET /api/articles/{id}` still serves from
  OpenSearch (`GetArticleById` → `SearchRepository.GetByIdAsync`). No DB.

## Facet contract (the crux)

| Facet | Field | Scope | Size | Order | Meaning |
|---|---|---|---|---|---|
| `fac_years`  | `publishedAt` (Year)  | base set (date-exempt) | 10  | **key desc**     | top-10 most-recent years, persists |
| `fac_months` | `publishedAt` (Month) | filtered by **year**      | 12  | **key asc**    | real months of the selected year |
| `fac_days`   | `publishedAt` (Day)   | filtered by **year+month**| 31  | **key asc**    | real days of the selected year+month |

`fac_months`/`fac_days` are emitted only when their parent level(s) are
selected; otherwise they are empty.

## Non-goals / anti-goals

- No database access on any read path (search, list, **detail**).
- No re-index / mapping change: `publishedAt` is already a date field.
- Not a calendar widget — a tree of real buckets per level.
- Do not break the existing `fromDate` / `toDate` raw-range capability or its
  validation (they remain; the UI simply does not use them today).

## Constraints

- **Decoupling rule** (CLAUDE.md): OpenSearch lives only inside
  `SearchRepository`. No `OpenSearchClient` in handlers/UI. `year/month/day` are
  plain `int?` on the query record — no third-party leakage.
- **Tests**: xUnit + NSubstitute + FluentAssertions + Bogus. In-Memory only in
  tests. Per-service `<Service>.Unit.Tests` / `<Service>.Integration.Tests`.
- **Time zone**: UTC day boundaries, matching the existing `fromDate`/`toDate`
  behavior (start-of-day `GTE`, end-of-day `LT +1d`).
- **Validation**: `year/month/day` null-allowed; when non-null:
  `year` ∈ [1970, currentYear+1], `month` ∈ [1,12], `day` ∈ [1,31]. Applied to
  all four validators.
- **Backward compatibility**: `SearchFacets` gains `Years/Months/Days`;
  existing consumers ignore new fields.

## Approaches considered

- **A (CHOSEN) — data-driven tree facets.** `year/month/day` int params +
  three `date_histogram` aggregations on `publishedAt`, each scoped to its level
  with the sizes/ordering above, plus a `post_filter` that drives the hits.
  User sees only buckets with data; the years list persists because the date
  range lives in `post_filter`, not the main query. Fits the reactive-facet
  architecture already shipped and the "articles published that year" semantic.
- **B (REJECTED) — static client-side.** Fixed 1..12 / 1..31 lists the frontend
  generates; backend maps only the selection to a range. Rejected: shows empty
  buckets (a month/day with 0 articles), and the user wants *real* months/days.

## Design

### Backend

- **Query model** — add `int? Year, int? Month, int? Day` to
  `ArticleSearchQuery`, `ArticleSearchRequest`, `GetAllArticlesQuery`,
  `GetArticlesRequest`.
- **`SearchRepository.SearchAsync`** — the crux is *where the date range lives*:
  - **Main `query`** = full-text (`must`) + keyword facet filters
    (`companies/persons/…`). **No date range here.**
  - **`post_filter`** = inclusive range from the deepest selected level:
    - year → `GTE 01-01-{year}`, `LT 01-01-{year+1}`
    - + month → `GTE {year}-{month}-01`, `LT` first day of next month
    - + day → `GTE {year}-{month}-{day}`, `LT` +1 day
    - All UTC. Combined with any `fromDate`/`toDate` by AND.
    - `post_filter` narrows **hits only**; aggregations run on the main-query
      result set, so `fac_years` is not collapsed to the selected year.
  - **Aggregations** (see the Facet contract table for size/order):
    - `fac_years`  = top-level `date_histogram` calendar_interval **Year**,
      `size 10`, order **key desc** (most recent first) → top-10 recent years
      over the base set.
    - `fac_months` = `filter` agg [range **year**] → inner `date_histogram`
      calendar_interval **Month**, `size 12`, order **key asc** → real months
      of the selected year.
    - `fac_days`   = `filter` agg [range **year+month**] → inner
      `date_histogram` calendar_interval **Day**, `size 31`, order **key asc** →
      real days of the selected year+month.
    - **Keyword facets** (`companies/…`): nested under a `filter` agg
      [range year+month+day] so they **re-scope to the drilled selection**
      (decided: K1).
  - **Extraction**: derive `Years/Months/Days` (`int[]`) from the (possibly
    nested) bucket keys; each bucket key is a bucketed epoch, parsed to
    `DateOnly` and the wanted field read. Preserve the facet ordering from the
    buckets (already sorted as specified).
- **`SearchFacets`** — add `int[] Years`, `int[] Months`, `int[] Days`.
- **Validators** — add the three range rules to
  `SearchQueryValidator`, `GetAllArticlesQueryValidator`,
  `ArticleSearchRequestValidator`, `GetArticlesRequestValidator`.

### Frontend

- `search-query.model.ts` / `ArticleSearchQuery`: add `year?`, `month?`,
  `day?` (`number`).
- `search-state.service.ts`: add `_year/_month/_day` signals + setters.
  - `setYear` resets month+day; `setMonth` resets day.
  - `toSearchQuery()` emits `year/month/day` when set; `reset()` clears them.
- **`date-drilldown` UI** (a tree, not dropdowns): in the filters panel.
  - Year nodes from `results.facets.years` (top-10, count desc, always shown).
  - Selecting a year expands its node with month children from
    `results.facets.months` (real months of that year, asc).
  - Selecting a month expands its node with day children from
    `results.facets.days` (real days of that year+month, asc).
  - Each node click fires a new search via the state setters (which re-issue the
    query through the existing search flow).
- `search.component`: re-issue the search when a date level changes.
- `article.service`: no change — it posts the whole query object.

### Detail page

No change. Served from OpenSearch. Confirmed the requirement is already met.

## Tests (4 tiers)

1. **TDD — Unit (xUnit)**
   - `NetJournal.Search.Unit.Tests`:
     - `SearchQueryHandler` passes `year/month/day` through to the repository.
     - Range building + bucket extraction as **pure methods** (given
       `year/month/day` → expected `GTE/LT` boundaries; given nested bucket keys
       → expected `int[]` in the specified order).
     - Validators reject out-of-range `year/month/day` and accept null.
   - `search-state.service.spec.ts`: `setYear`/`setMonth` reset children;
     `toSearchQuery` emits them; `reset` clears them.
   - `date-drilldown` component spec: tree renders years from facets; clicking a
     year shows its months and emits the year; clicking a month shows its days
     and emits year+month; parent change resets children.
2. **Integration — `NetJournal.Search.Integration.Tests`** (real OpenSearch)
   - Index docs at `2026-01-01`, `2026-06-01`, `2025-06-01` (+ extra 2026-06
     docs so month 06 is the top bucket).
   - Assert:
     - `fac_years` = `[2026, 2025]` (key desc, most recent first) **even when
       `year=2026` is selected** (persist check).
     - `year=2026` → `fac_months` = `[1, 6]` (asc); hits = that year's docs.
     - `year=2026 & month=06` → `fac_days` non-empty (asc); hits = that day's
       docs.
     - `year=2025` → `fac_months` = `[6]` (does not leak 2026's months).
3. **E2E — Cypress** (`cypress/e2e/search.cy.ts`, mocked API)
   - Extend the mock `facets` with `years/months/days`.
   - New `it()` blocks: click a year → request body includes `year`, and month
     nodes appear from `facets.months`; click a month → body includes
     `year`+`month`, day nodes appear from `facets.days`; changing the year
     resets month/day.
4. **E2E — full** (`tests/e2e/full-flow.spec.ts`, live pipeline, no seed)
   - **Data-driven, no hard-coded year**: from a real GATE result read its
     `publishedAt` year, `POST /api/articles/search` with that `year`, assert
     `total > 0`, the article present in hits, and `facets.months` non-empty.
     Optionally drill into the article's month. Stays live-strict (a broken link
     fails the gate, not a hollow pass).

## Decided

- **K1** — keyword facets re-scope to the drilled selection (nested under
  `filter(year+month+day)`).
- **Years order** — `fac_years` is **key desc** (most recent year first), *not*
  by count. `fac_months`/`fac_days` stay **key asc**.

## Calls made by the designer (check while reading)

- Facet fields typed `int[]` (vs `string[]` of the keyword facets) for numeric
  semantics; frontend parses to numbers.
- `fac_years` order is **key desc** (most recent year first), per user — *not*
  by count. `fac_months`/`fac_days` stay **key asc**.
- `fromDate`/`toDate` kept as a raw-range capability, unchanged.
- `fac_months`/`fac_days` are data-driven (real buckets) with max sizes 12/31 —
  not static calendar lists.
- e2e-full date step derives the year from the GATE article itself (data-driven).
- Exact OpenSearch.Client call shape for `post_filter`, nested
  `filter→date_histogram`, and per-facet `order`/`size` is confirmed during the
  first TDD step; the design pins the *behavior*, not the API spelling.

## Left to the builder

- Widget: tree of bucket rows per level, expand on select, accessible.
- Empty-state UX when a level yields no children.
- Whether to surface per-bucket counts in the tree (not in v1; `int[]` only).
