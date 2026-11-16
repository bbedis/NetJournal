# Date drilldown (year → month → day) — implementation plan

Date: 2026-11-15 · Spec: [`2026-11-14-date-drilldown-design.md`](./2026-11-14-date-drilldown-design.md)
· Status: **EXECUTED (2026-11-16)** — Phases 0–6 done. Backend unit + integration green (98 tests,
real OpenSearch). Frontend unit green (109). Cypress e2e + Playwright full-flow are written but
could not be run green in this environment (Cypress 16/Node-22 webpack-preprocessor incompat affecting
all specs; full-flow needs the live LLM pipeline, LM Studio :1234 was down). See `git log`.

Objectif : implémenter la spec approuvée (tree de dates data-driven, facets
`date_histogram` scopées par niveau, lecture 100 % OpenSearch). Toute lecture
reste sans Postgres. Règle de découplage respectée : `OpenSearch.Client` reste
confiné à `SearchRepository.cs`.

**REV 2026-11-15 (décision utilisateur — remplace le design `post_filter`)** :
modèle de filtrage **unifié** — l'année/mois/jour se comporte exactement comme
les filtres keywords : le range date drillé vit dans le **bool principal**
(à l'endroit que occupaient `fromDate/toDate`), et TOUTES les facettes
(years/months/days/keywords) sont recalculées sur l'ensemble filtré → elles
**reflètent l'état des filtres actifs** (`year=2026` → `fac_years = [2026]` ;
`companies=["Acme"]` → `fac_companies = ["Acme"]`, comportement identique aux
facets keywords existantes). **Pas de `post_filter`, pas d'aggs `filter`
imbriquées.** Conséquences :
- `fac_years` ne « persiste » plus : une année sélectionnée n'affiche que
  cette année. Pour changer d'année : **désélectionner d'abord** (re-clic),
  comme pour changer d'entreprise.
- `fromDate`/`toDate` **retirés de l'API** et du `SearchRepository` (non
  utilisés par l'UI, remplacés par le drilldown). Breaking change : si un
  client les envoie encore, les champs sont ignorés (documenter dans le
  commit).
- **Chaque filtre est supprimable** : re-clic sur un nœud date sélectionné =
  désélection du niveau (le parent reste : `setYear(null)` / `setMonth(null)`
  / `setDay(null)`), chips keywords existantes inchangées, bouton « Clear all
  » efface date + keywords (state.reset()).

**Ordre d'exécution : TDD strict** — à chaque phase : test rouge → implémentation
→ vert → commit. Commandes de validation :

- Backend : `dotnet test src/backend/`
- Frontend unit : `npm run test:unit --prefix src/frontend/netjournal-app`
- E2E Cypress : `npm run e2e --prefix src/frontend/netjournal-app` (mocked API)
- E2E full : `docker compose -f docker-compose.e2e.full.yml up` puis Playwright (`tests/e2e/full-flow.spec.ts`)

Légende : ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

---

## Phase 0 — Cadrage & garde-fous (≈ 15 min)

- [ ] **T0.1** `git status` : working tree propre ; sinon synchroniser avec l'équipe avant de toucher quoi que ce soit.
- [x] **T0.2** Relecture de la spec + des décisions fixes : **modèle unifié** (REV 2026-11-15 :
  range date dans le bool principal, facettes = filtres actifs, pas de `post_filter`),
  `fac_years` en **key desc**, `fac_months`/`fac_days` en **key asc**,
  tailles 10/12/31, bornes UTC (GTE / LT+1d), validation `year ∈ [1970, currentYear+1]`,
  `month ∈ [1,12]`, `day ∈ [1,31]`, nuls autorisés.
- [x] **T0.3** ⚠️ Nuance **obsolète (REV 2026-11-15)** : `fromDate`/`toDate` sont
  **retirés de l'API et du `SearchRepository`** — la nuance de rescoping ne se
  pose plus ; le range date drillé vit dans le bool principal (modèle unifié).
  Breaking change à documenter dans le commit.
- [x] **T0.4** Baseline verte avant toute modification :
  `dotnet test src/backend/` et `npm run test:unit --prefix src/frontend/netjournal-app`.

---

## Phase 1 — Backend : modèles de requête + validation (TDD)

Fichiers concernés (chemins exacts) :

| Rôle | Fichier |
|---|---|
| Query records | `src/backend/NetJournal.Search/Application/SearchQuery.cs` |
| Request DTOs | `src/backend/NetJournal.Search/Application/SearchRequests.cs` |
| Handlers | `src/backend/NetJournal.Search/Application/SearchQueryHandlers.cs` |
| Endpoints + mapping | `src/backend/NetJournal.Search/Program.cs` |
| Validators (×4) | `src/backend/NetJournal.Search/Validators/SearchQueryValidator.cs` |
| Tests unit | `src/backend/NetJournal.Search.Unit.Tests/SearchQueryValidatorTests.cs` (+ `SearchQueryHandlerTests.cs`, `GetAllArticlesQueryHandlerTests.cs`) |

### T1.1 🔴 Tests de validation (rouge) ✅ fait

Dans `SearchQueryValidatorTests.cs` (ou un nouveau
`DateDrilldownValidatorTests.cs` si la classe existe déjà et est encombrée) :

- [ ] `year` rejeté si `< 1970` ou `> DateTime.UtcNow.Year + 1` ; accepté à 1970 et `currentYear+1`.
- [ ] `month` rejeté si `0`, `13`, négatif ; accepté 1 et 12.
- [ ] `day` rejeté si `0`, `32` ; accepté 1 et 31.
- [ ] Les trois `null` → valides (aucune règle ne casse le chemin existant).
- [ ] Couvrir les **4 validators** : `SearchQueryValidator`, `GetAllArticlesQueryValidator`,
  `ArticleSearchRequestValidator`, `GetArticlesRequestValidator`.
- [ ] 🧪 `dotnet test src/backend/ --filter DateDrilldown` → rouge (props inexistantes).

### T1.2 🟢 Modèles + rules ✅ fait

- [ ] `SearchQuery.cs` :
  - `ArticleSearchQuery` : ajouter `int? Year = null, int? Month = null, int? Day = null`
    (position : juste après `ToDate`, avant `Page`).
  - `GetAllArticlesQuery` : idem.
  - `SearchFacets` : ajouter `int[] Years = [], int[] Months = [], int[] Days = []`
    en paramètres **optionnels** de fin → constructeurs existants à 6 args restent compilables
    (backward compat, spec §Constraints).
- [ ] `SearchRequests.cs` : `ArticleSearchRequest` et `GetArticlesRequest` :
  ajouter `int? Year = null, int? Month = null, int? Day = null`.
- [ ] `SearchQueryValidator.cs` : ajouter les 3 rules aux 4 validators.
  **Refactor propre** : extraire une règle statique partagée
  (ex. `SearchValidationLimits.ValidYear / ValidMonth / ValidDay` ou un
  `AddDateDrilldownRules<T>` via selectors) pour éviter 12 copies.
- [ ] `Program.cs` :
  - `POST /api/articles/search` : passer `request.Year, request.Month, request.Day`
    au constructeur `ArticleSearchQuery`.
  - `GET /api/articles` : idem pour `GetAllArticlesQuery`.
- [ ] `SearchQueryHandlers.cs` : `GetAllArticlesQueryHandler.HandleAsync` → transmettre
  `query.Year/Month/Day` dans le `ArticleSearchQuery` qu'il construit.
- [x] **REV** : **RETIRER** `FromDate`/`ToDate` des 2 query records, des 2 request
  DTOs, des 4 validators (rules de format date), du mapping `Program.cs`, du
  handler, de `SearchRepository` (bloc date-range du bool) et des tests
  existants (`IsValid_ShouldFail_WhenFromDateIsInvalid` supprimé). Toutes les
  constructions positionnelles converties en arguments nommés.

### T1.3 🔴 Tests de passthrough (rouge) + 🟢 ✅ fait

- [ ] `SearchQueryHandlerTests.cs` / `GetAllArticlesQueryHandlerTests.cs` :
  - le handler transmet `year/month/day` au repository (capturer via
    `Arg.Do<ArticleSearchQuery>` NSubstitute).
  - `year` seul, `year+month`, `year+month+day`, tous nuls.
- [ ] 🧪 `dotnet test src/backend/` → vert (les tests de range/buckets arrivent en Phase 2).

**Checkpoint 1** : build vert, tests verts, `git commit`
("feat(search): add year/month/day params + validation").

---

## Phase 2 — Backend : `SearchRepository.SearchAsync` (le cœur, TDD)

Fichiers : `src/backend/NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs`,
tests unit dans `NetJournal.Search.Unit.Tests` (méthodes pures), tests intégration
dans `NetJournal.Search.Integration.Tests` (réel OpenSearch Testcontainers).

### T2.1 🔴 Tests unit des méthodes pures (rouge)

Extraire de `SearchRepository` deux unités pures testables sans OpenSearch
(statiques ou classe interne) :

- [ ] **Range** : `BuildDateRange(int? year, int? month, int? day)` →
  `(DateTime? gte, DateTime? lt)` UTC :
  - `year=2026` → `GTE 2026-01-01T00:00Z`, `LT 2027-01-01T00:00Z`.
  - `year=2026, month=2` → `GTE 2026-02-01`, `LT 2026-03-01` (bordure fin de mois,
    y compris année bissextile `month=2, year=2028` → `LT 2028-03-01`).
  - `year=2026, month=12, day=31` → `GTE 2026-12-31`, `LT 2027-01-01`.
  - tous nuls → `(null, null)` (pas de range).
- [ ] **Extraction de buckets** : `ExtractDateField(IEnumerable<long> bucketKeysUtcMs, DateUnit unit)`
  → `int[]` :
  - clés epoch ms de `date_histogram` → années/mois/jours.
  - **l'ordre des buckets est préservé** (pas de re-sort) : l'ordre spec
    (desc/asc) est porté par l'agrégation elle-même — test avec entrées
    `[2025-01-01, 2026-01-01]` → `[2025, 2026]` (ordre d'entrée).
- [ ] 🧪 rouge attendu.

### T2.2 🟢 Refactor de `SearchAsync` (le crux : où vit la date)

Dans `SearchRepository.SearchAsync` (le bloc `FromDate/ToDate` est déjà retiré — T1.2 REV) :

- [ ] **Range date drillée dans le bool principal** (modèle unifié REV 2026-11-15 —
  **pas de `post_filter`**). Remplace le bloc supprimé : `b.Filter(f => f.DateRange(...))`
  sur `publishedAt` avec la range la plus profonde sélectionnée via `BuildDateRange` :
  - `year` → range year ; `+ month` → range year+month ; `+ day` → range year+month+day.
  - Aucun niveau sélectionné → pas de clause date (recherche inchangée).
  - ⚠️ Vérifier l'appellation exacte dans `OpenSearch.Client` (`DateRange` avec
    `GreaterThanOrEquals`/`LessThan` sur `publishedAt`) au premier build — le
    design fixe le **comportement**, pas la syntaxe client.
- [ ] **Agrégations** (augmenter le bloc `.Aggregations` actuel — TOUTES top-level) :
  - `fac_years` : `date_histogram` sur `publishedAt`, `calendar_interval=Year`,
    `size 10`, `order key desc` → années de l'ensemble filtré (top-10 récentes
    si rien de sélectionné ; `[year]` si une année est choisie — modèle unifié).
  - `fac_months` : `date_histogram` top-level `calendar_interval=Month`,
    `size 12`, `order key asc` — **émise seulement si `year != null`**, sinon
    tableau vide (le bool principal est déjà scopé sur l'année → mois réels de
    cette année).
  - `fac_days` : `date_histogram` top-level `calendar_interval=Day`,
    `size 31`, `order key asc` — **émise seulement si `year != null &&
    month != null`**.
  - **Facettes keywords** (`fac_companies`…`fac_tags`) : **inchangées** (aggs
    `terms` top-level) — elles héritent automatiquement du plein scope
    (full-text + keywords + range date), le tout étant dans le bool principal.
- [ ] **Extraction** : `Years/Months/Days` (`int[]`) depuis les clés des buckets
  (epoch ms → `DateOnly` UTC → champ voulu), en préservant l'ordre ; `[]` si le
  parent n'est pas sélectionné.
- [ ] Construire `SearchFacets` avec les 3 nouveaux tableaux.
- [ ] **Vérification découplage** (CLAUDE.md) : aucun `using OpenSearch.Client`
  hors `SearchRepository.cs` ; `int?` plaine dans les query records.
- [ ] 🧪 `dotnet test src/backend/` → vert unit.

**Checkpoint 2** : commit "feat(search): date drilldown aggregations (unified filter model)".

### T2.3 🔴🟢 Tests d'intégration (OpenSearch réel, Testcontainers)

Nouveau fichier `src/backend/NetJournal.Search.Integration.Tests/DateDrilldownSearchIntegrationTests.cs`
(même pattern que `IndexerIntegrationTests.cs` : `IAsyncLifetime`, conteneur
`opensearchproject/opensearch:2.17.0` single-node + index unique
`netjournal-articles-{guid}` — un fixture **léger, OpenSearch seul** suffit ici,
sans Postgres/RabbitMQ, car `SearchAsync` ne touche que l'index).

Seed (via `SearchRepository.IndexAsync` avec articles Bogus, `PublishedAt` fixées UTC) :
`2026-01-01`, `2026-06-01`, `2026-06-15` (2 docs en 06 → bucket top), `2025-06-01`.

- [ ] **Aucune sélection** : `fac_years = [2026, 2025]` (key desc, 2026 d'abord) ;
      `fac_months = []` ; `fac_days = []` ; hits = tous les docs.
- [ ] **Facettes = filtres actifs** : `year=2026` → `fac_years = [2026]`
      (modèle unifié — le facet reflète le filtre, comme pour une company).
- [ ] `year=2026` → `fac_months = [1, 6]` (asc) ; hits = uniquement les docs 2026.
- [ ] `year=2026, month=6` → `fac_days` contient `[1, 15]` (asc) ; hits = docs des
      jours 1 et 15 de juin 2026 uniquement.
- [ ] **Pas de fuite** : `year=2025` → `fac_months = [6]` (pas les mois de 2026).
- [ ] **K1** : doc 2026-06-15 avec `Companies=["Acme"]`, les autres avec
      `["Beta"]` → `year=2026, month=6` : `fac_companies = ["Acme"]` (rescope) ;
      sans sélection : les deux.
- [ ] **Plein scope automatique** : `companies=["Acme"], year=2026` →
      hits = doc Acme uniquement ; `fac_years = [2026]` ; `fac_months = [6]` ;
      `fac_companies = ["Acme"]`. Et `year=2026` sans company →
      `fac_companies = ["Beta", "Acme"]` (les deux) ; `companies=["Beta"],
      year=2025` → `fac_months = [6]`.
      → AUCUNE facette ne doit ignorer les filtres actifs (modèle unifié).
- [ ] 🧪 `dotnet test src/backend/NetJournal.Search.Integration.Tests` → vert
      (nécessite Docker actif).

**Checkpoint 3** : commit "test(search): date drilldown integration tests".

---

## Phase 3 — Frontend (TDD)

Fichiers :

| Rôle | Fichier |
|---|---|
| Query model | `src/frontend/netjournal-app/src/app/shared/models/search-query.model.ts` |
| SearchResult/Facets model | `src/frontend/netjournal-app/src/app/shared/models/article.model.ts` |
| State | `src/frontend/netjournal-app/src/app/core/search-state.service.ts` (+ spec) |
| Composant tree (nouveau) | `src/app/shared/components/date-drilldown/` |
| Page search | `src/app/features/search/search.component.ts` / `.html` (+ spec) |
| Service | `src/app/core/article.service.ts` (**sans changement**) |

### T3.1 🔴🟢 Models + `SearchStateService`

- [ ] `search-query.model.ts` : `year?: number; month?: number; day?: number;`
- [ ] `article.model.ts` : `SearchFacets` ← ajouter `years?: number[]; months?: number[]; days?: number[];`
      (optionnels : les réponses de l'ancienne API restent typables).
- [ ] 🔴 `search-state.service.spec.ts` — nouveaux cas (d'abord) :
  - `setYear(y)` → `_year=y`, **et** `_month/_day` remis à null.
  - `setMonth(m)` → `_month=m`, `_day` remis à null.
  - `setDay(d)` → `_day=d`.
  - `toSearchQuery()` : émet `year/month/day` seulement si définis ; `reset()` les efface.
- [ ] 🟢 Implémentation dans `search-state.service.ts` :
  - signaux `private readonly _year/_month/_day = signal<number | null>(null)` +
    getters publics `year/month/day`.
  - `setYear(value: number | null)` : set year ; si `value` fourni →
    `_month.set(null); _day.set(null)`. (Accepter `null` pour "désélectionner".)
  - `setMonth(value: number | null)` : idem, réinitialise `_day`.
  - `setDay(value: number | null)`.
  - `toSearchQuery()` : `...(this._year() !== null && { year: this._year()! })`
    (idem month/day) + inclure dans le type de retour.
  - `reset()` : `_year/_month/_day` → null.
- [ ] 🧪 `npm run test:unit --prefix src/frontend/netjournal-app` → vert.

**Checkpoint 4** : commit "feat(ui): year/month/day state with cascade reset".

### T3.2 🔴🟢 Composant `date-drilldown` (le tree)

Nouveau `src/app/shared/components/date-drilldown/`
(`date-drilldown.component.ts` / `.html` / `.spec.ts`) — même pattern que
`search-filters` (standalone, `inject(SearchStateService)`).

Structure tree (lignes de buckets, pas de selects) :

```
📅 Date
 ├─ 2026            ← node level 1 (facets.years, desc, toujours visibles)
 │   ├─ January     ← level 2 (facets.months, asc, visibles si année sélectionnée)
 │   │   └─ 1, 15   ← level 3 (facets.days, asc, visibles si mois sélectionné)
 └─ 2025
```

- [ ] 🔴 Spec (`date-drilldown.component.spec.ts`) d'abord :
  - rend les années depuis `state.results.facets.years` (toutes si rien de
    sélectionné ; uniquement la sélectionnée sinon — modèle unifié).
  - clic sur une année → émet `setYear(y)` (espion sur le service) + le nœud s'expand
    et affiche les mois depuis `facets.months`.
  - clic sur un mois → émet `setYear`+`setMonth` (year déjà actif) ; jours depuis
    `facets.days` visibles.
  - clic sur un jour → émet `setDay`.
  - **désélection (REV 2026-11-15)** : re-clic sur un nœud **sélectionné** →
    setter `null` pour ce niveau seulement (re-clic année → `setYear(null)`
    et cascade mois/jours ; re-clic mois → `setMonth(null)`, l'année reste ;
    re-clic jour → `setDay(null)`, année+mois restent). Visuellement : le nœud
    sélectionné est distinct (aria-selected) et rétracte ses enfants au
    re-clic.
  - **les enfants affichés viennent toujours des facets de la dernière réponse**
    (après `year=2026`, `facets.years = [2026]` → plus d'autres années à
    cliquer ; on en change en désélectionnant d'abord, comme pour une chip
    keyword).
- [ ] 🟢 Implémentation :
  - Entrées : `state.year/month/day` (sélection courante) + `state.results.facets`.
  - Sorties : appeler les setters du service (le search re-fire est géré en T3.3 —
    le composant ne lance **jamais** lui-même de recherche).
  - Affichage des mois : label lisible (`Jan`…`Dec`) via
    `Intl.DateTimeFormat('en-US', { month: 'short' })` ; valeur = `number`.
  - États :
    - année sélectionnée mais `facets.months` vide → sous-état discret
      « no articles » (empty-state UX exigée par la spec, left-to-builder).
    - pas de résultats du tout → section datée masquée (cohérent avec
      `search-filters` qui rend `[]`).
  - **Accessibilité** (spec : "accessible") : `role="tree"` /
    `role="treeitem"`, `aria-level`, `aria-expanded` sur les nœuds parent,
    `aria-selected` sur la sélection, navigation clavier (↑/↓/←/→/Enter) et
    `tabindex` managé (roving tabindex) — buttons focusables natifs par défaut.
  - Styles : suivre les tokens CSS existants du projet (`var(--space-*)`,
    `var(--color-*)`) et le look des `.filter-chip` de `search-filters` ;
    indentation par niveau (padding-left croissant), icône chevron
    rotatif pour l'expansion.
- [ ] 🧪 unit vert.

**Checkpoint 5** : commit "feat(ui): date-drilldown tree component".

### T3.3 🟢 Wiring `search.component`

- [ ] `search.component.html` : insérer `<app-date-drilldown />` dans
      `<aside class="filters-panel">` (au-dessus des facettes keyword
      `app-search-filters`) ; inclure le composant dans `imports` du
      `SearchComponent`.
- [ ] `search.component.ts` :
  - étendre le `facetEffect` (ou ajouter un `dateEffect` dédié, plus lisible) :
    ré-exécuter `runSearch()` quand `state.year/month/day` passe à non-null.
    ⚠️ Subtilité : le reset d'un enfant par un parent (setYear) ne doit pas
    double-tirer une recherche — l'effect Angular coalesce par tick, mais
    vérifier au test que **une seule** requête part par clic (assert dans la
    spec du composant via espion `ArticleService.search`).
  - condition du bouton "Clear all" : y ajouter
    `year !== null || month !== null || day !== null` ; `clearFilters()`
    passe déjà par `state.reset()` (qui efface les 3 niveaux) → OK.
  - getters `year/month/day` exposés au template (pattern existant).
- [ ] `search.component.spec.ts` : clic sur un nœud date →
    `articleService.search` appelé avec `year` (puis `year+month`, etc.) ;
    `clearFilters` → reset complet.
- [ ] `article.service.ts` : **aucun changement** (poste l'objet query entier).
- [ ] 🧪 `npm run test:unit` → vert.

**Checkpoint 6** : commit "feat(ui): wire date drilldown into search page".

---

## Phase 4 — E2E Cypress (mocked API)

Fichier : `src/frontend/netjournal-app/cypress/e2e/search.cy.ts`.

- [ ] **Mock** : étendre `searchResponse.facets` de
      `years: [2026, 2025]`, `months: [1, 6]`, `days: [1, 15]`
      (le stub Cypress renvoie le même corps quelle que soit la requête —
      les tests assertent sur **le body de la requête** et le rendu du tree).
- [ ] Nouveaux blocs `it()` :
  - « date tree shows top years from facets » : visite `/search`, attend
    `@searchArticles`, voit les nodes `2026` et `2025`.
  - « clicking a year re-searches with `year` and expands months » :
    clic node 2026 → `request.body` contient `year: 2026` ; nodes mois
    `Jan` et `Jun` visibles (depuis `facets.months`).
  - « clicking a month re-searches with `year`+`month` and expands days » :
    body contient `{ year: 2026, month: 1 }` ; nodes jours `1` et `15` visibles.
  - « clicking a day re-searches with `year`+`month`+`day` » :
    body contient `{ year: 2026, month: 6, day: 15 }`.
  - « clicking the selected year again deselects it » (modèle unifié) :
    sélectionner 2026 → Jun → 15, puis re-clic 2026 → le **dernier** body
    contient **ni** `year` **ni** `month` **ni** `day` (désélection en
    cascade) ; nodes mois/jours rétractés, liste des années complète de
    nouveau.
  - (option) « clear all resets date tree » : `clearFilters` → les 3
    niveaux effacés (body sans `year/month/day`).
- [ ] 🧪 `npm run e2e --prefix src/frontend/netjournal-app` → vert.

**Checkpoint 7** : commit "test(e2e): date drilldown cypress specs (mocked)".

---

## Phase 5 — E2E full (pipeline live, Playwright)

Fichier : `tests/e2e/full-flow.spec.ts`.

- [ ] Nouveau test **après** la gate de readiness (les tests sont séquentiels,
      la gate garantit un article live enrichi) — **data-driven, zéro année
      hardcodée** (contrainte spec) :

```ts
test(`UI/API: date drilldown from live "${GATE_QUERY}" article`, async ({ request, page }) => {
  // 1. re-poller la recherche gate et prendre le PREMIER hit réel
  // 2. year = Number(new Date(hit.publishedAt).getUTCFullYear())
  // 3. POST /api/articles/search { query: GATE_QUERY, year }
  //    → assert total > 0, hit.id présent dans hits, facets.months non-vidé
  // 4. (optionnel drill) POST { query: GATE_QUERY, year, month }
  //    → total > 0, facets.days non-vidé
});
```

  - Rester **live-strict** : si `publishedAt` est null sur le hit gate,
    faire échouer avec un message explicite (pas de hollow pass).
- [ ] 🧪 E2E full complet (composer `docker-compose.e2e.full.yml` + Playwright)
      → vert, y compris tous les tests existants (non-régression).

**Checkpoint 8** : commit "test(e2e): live date drilldown full-flow step".

---

## Phase 6 — Recette finale & clôture

- [ ] **T6.1** Régression globale :
  - `dotnet test src/backend/`
  - `npm run test:unit --prefix src/frontend/netjournal-app`
  - Cypress e2e (mocked)
  - E2E full (live) — au minimum si Docker est dispo.
- [ ] **T6.2** Checklist conformité (CLAUDE.md + spec) :
  - [ ] Aucune fuite `OpenSearch.Client` hors `SearchRepository.cs`
        (`grep -r "using OpenSearch.Client" src/backend` → 1 seul fichier).
  - [ ] Aucune lecture Postgres sur les chemins read
        (`/api/articles`, `/api/articles/search`, `/api/articles/{id}`) —
        la page détail reste servie par OpenSearch (`GetArticleByIdQuery`).
  - [ ] `year/month/day` : `int?` plain dans les records, JSON camelCase
        (`year/month/day`, `facets.years/months/days`).
  - [ ] Backward compat : un client qui ne passe pas `year/month/day` et qui
        ignore les nouveaux facet fields fonctionne inchangé (test d'intégration
        « aucune sélection » le couvre).
  - [ ] `fromDate`/`toDate` : **retirés** de l'API et du repository (REV
        2026-11-15) ; un client qui les envoie encore a les champs ignorés
        (breaking change, documenté).
- [ ] **T6.3** UI manuelle (si possible) : parcours annuel → mois → jour sur
      des données réelles, vérifiquer expansion/collapse, état vide, accessibilité
      clavier, responsive (filtre panel passe en pleine largeur < 1024px).
- [ ] **T6.4** MàJ du statut de la spec :
      `2026-11-14-date-drilldown-design.md` →
      `Status: **APPROVED — IMPLEMENTED** (plan: 2026-11-14-date-drilldown-plan.md)`.
- [ ] **T6.5** `git status` propre, commits granulaires par phase ; pas de push
      sans demande explicite.

---

## Risques & points de vigilance

| # | Risque | Mitigation |
|---|---|---|
| 1 | **Appellation exacte** `OpenSearch.Client` pour `DateHistogram` + `CalendarInterval` + `Order(Key(Descending))` | Confirmé au **premier build** du T2.2 (le design fixe le comportement, pas la syntaxe). Si l'`order key` sur date_histogram n'existe pas en API client → fallback : les buckets date_histogram calendar sont déjà émis en ordre de clé, on s'appuie sur l'ordre par défaut (asc) et on inverse côté extraction **uniquement pour `fac_years`** (test unit T2.1 couvre les deux ordres). |
| 2 | **Facettes reflètent les filtres actifs** (modèle unifié) : `year=2026` → `fac_years=[2026]` — c'est la décision UX (2026-11-15), pas un bug ; ne pas « corriger » en ré-introduisant une persistance | Test d'intégration dédié T2.3 + Cypress « re-clic désélectionne ». |
| 3 | **Breaking change** : suppression `fromDate/toDate` de l'API | Documenté dans le commit ; aucune API UI ne les utilisait (vérifié : aucun `fromDate/toDate` dans `src/frontend`). |
| 4 | Double requête au clic (parent set + enfant reset) dans le new search flow | Test d'espion `ArticleService.search` « une seule requête par clic » (T3.3) ; effects Angular coalescent par tick. |
| 5 | `publishedAt` null sur certains docs → pas de bucket date, mais `fac_years` reste non-vidé si d'autres docs datés | Acceptable (data-driven) ; l'e2e full échoue explicitement si le GATE article est sans date (live-strict). |
| 6 | Conteneurs Testcontainers : port 9200 occupé en local | Pattern existant déjà géré (port aléatoire + `TEST_OPENSEARCH_HOST_PORT`) — le réutiliser. |

## Hors périmètre (rappel non-goals)

- Pas de calendrier / grille de dates.
- Pas de reindex ni de changement de mapping (`publishedAt` déjà `date`).
- Pas de counts par bucket dans le tree (v1 : `int[]` uniquement).
- `fromDate`/`toDate` **retirés** de l'API (REV 2026-11-15) — remplacés par le date drilldown.
