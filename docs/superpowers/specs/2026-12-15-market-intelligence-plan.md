# Market intelligence — implementation plan

Date: 2026-12-15 · Spec : [`2026-12-15-market-intelligence-design.md`](./2026-12-15-market-intelligence-design.md) (DRAFT → approve before Phase 0)
· Status : **DRAFT — not executed**

Objective: implement the approved spec — new service `NetJournal.Market` (run modes
`api` / `collect` / `articles`), PostgreSQL market tables + seed, free-provider wrappers
(confined behind `IMarketDataProvider`), 20-min quota-paced collection CronJob with
per-platform parallelism (`Market:MaxParallelFetches`, dev 1), bilingual FR+EN daily
LLM articles, management API (open in dev, `X-API-Key` outside dev), separate
`market-admin` Angular app, and full deployment artifacts (docker, k8s, crons,
azure-pipelines, E2E-Market).

Project rules (CLAUDE.md): third-party libs confined to wrappers (no `Npgsql`/`Dapper`/
provider `HttpClient` outside Infrastructure); house `IDispatcher`, no MediatR; fakes /
In-Memory **only in tests**; xUnit + NSubstitute + FluentAssertions + Bogus; NuGet latest
via `dotnet add package`, never `Version="*"`; context7 for any new library docs; run
`dotnet test src/backend/` after each backend change.

**Legend**: ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

---

## Décisions lockées (le design laissait ces points « au builder »)

1. **Projects**: `NetJournal.Market` (Web SDK) + `NetJournal.Market.Unit.Tests` +
   `NetJournal.Market.Integration.Tests`, added to `NetJournal.sln` (new GUIDs). Market
   references `NetJournal.Shared` (Dapper/Npgsql/Dispatcher/FluentValidation already there).
2. **Run-mode switch**: `Market:RunMode` env (`api`|`collect`|`articles`). `Program.cs`:
   `collect`/`articles` → build host, run the pipeline **once**, exit with code (K8s
   CronJob); `api` → WebApplication (K8s Deployment). One image, three workloads.
3. **Repository placement**: `IMarketProviderRepository`, `IMarketInstrumentRepository`,
   `IMarketQuoteRepository`, `IMarketRunRepository`, `IMarketArticleRepository` + Dapper
   wrappers live in **`NetJournal.Market/Infrastructure/Repositories`** (service-local,
   same interface→wrapper pattern as Shared's `IArticleRepository`/`PostgresArticleRepository`;
   Shared is not polluted with market-only contracts). I1 intent (no third-party leak)
   holds: Dapper/Npgsql appear only inside the wrappers.
4. **Providers**: `IMarketDataProvider` (one method: `GetDailyQuoteAsync(symbol, ct)`)
   + wrappers `FrankfurterDataProvider`, `EodhdDataProvider`, `TwelveDataProvider`,
   `AlphaVantageDataProvider`, `TiingoDataProvider`, `MarketstackDataProvider` in
   `Infrastructure/Market/Providers`; resolved by `market_provider.name` via factory
   (same shape as `SourceReaderFactory`). Placeholders (finnhub/fmp/polygon/stooq/yahoo)
   are **DB rows only** (`enabled=false`), no code until verified.
5. **LLM client**: Market-local `ILlmClient` + `LlmClient` wrapper (OpenAI SDK, `Llm:*`
   config keys, text mode, retry on empty) mirroring the Annotator's client — **no**
   promotion to Shared in this feature (would touch Annotator; noted as future cleanup).
6. **Quota accounting**: derived, no extra table — used-day = `market_quote.collected_at`
   in current GMT day (+ failed attempts counted from prior runs' `errors`); used-month
   same over the GMT month. Authorised = enabled ∧ day-remaining>0 ∧ month-remaining>0.
7. **Concurrency**: `Parallel.ForEachAsync` + `MaxDegreeOfParallelism =
   Market:MaxParallelFetches` (dev default **1**, prod env-overridable) — cap travels in
   the command (`CollectMarketCommand(int MaxParallelFetches)`) so handlers are
   unit-testable without `IConfiguration` (same decision as the collector plan #3).
   Per-minute pacing inside a provider = short `Task.Delay` gaps (pacing, **not**
   cooldown waits — 429s still persist `next_attempt_at`, never in-run delay).
8. **E2E-Market**: schema + API CRUD + admin-serve assertions only; **no live provider
   calls, no LLM** (keys absent in CI). Collection correctness = Integration.Tests with
   faked `IMarketDataProvider` (fakes in tests allowed). Spec §7.3 synced to this.
9. **Seed**: schema appended to `docker/init-db.sql` (+ `k8s/10-postgres.yaml` mirror);
   seed rows in a separate `docker/seed-market.sql` (providers with **verified** quotas,
   instruments list bounded by quotas) applied manually / via admin API — volumes don't
   re-run init-db (existing documented limitation).
10. **Auth**: `Authentication:ApiKey` required outside Development (Search middleware
    pattern, fixed-time compare); Development = open. `market-admin` sends the header
    from its environment in prod, none in dev.
11. **Admin app scaffold**: `npx @angular/cli@21 new netjournal-market-admin` in
    `src/frontend/` (standalone, signals, vitest via `@angular/build:unit-test` — mirror
    netjournal-app's builder config), then pages per spec §5.
12. **Articles candidate rule**: `|close−prev_close| / prev_close ≥ Market:Articles:MinChangePct`
    (default 2 %), commodities + indices first; both languages generated per topic
    (`Market:Articles:Languages` = `fr,en`), `UNIQUE(topic_key, language)` idempotent.

**Commandes de validation** :

- Backend unit+integration : `dotnet test src/backend/` (Docker requis pour Integration) ;
  si Docker indispo : `dotnet test src/backend/ --filter FullyQualifiedName!~Integration`
- Frontend (app + admin) : `npm run test:unit --prefix src/frontend/netjournal-app` et
  `npm run test:unit --prefix src/frontend/netjournal-market-admin`
- E2E-Market local : `docker compose -f docker-compose.market.e2e.yml up --abort-on-container-exit`
- Smoke dev : `docker compose -f docker-compose.dev.yml up` + `Market:RunMode=api` local

---

## Phase 0 — Cadrage (≈ 15 min)

- [ ] ✅ **T0.1** `git status` propre ; committer spec + plan :
      `docs: market-intelligence design + implementation plan (SDD steps 1-2)`.
- [ ] ✅ **T0.2** Relire spec §9 (decisions log) + décisions lockées ci-dessus.
- [ ] 🔴 **T0.3** Créer les 3 projets + sln :
      `dotnet new web -n NetJournal.Market -o src/backend/NetJournal.Market` ;
      `dotnet new xunit` ×2 (Unit/Integration Tests) ; `dotnet sln add` ×3 ;
      références : Market → Shared ; Tests → Market (+ Shared).
      Packages (latest, via CLI) : Market ← OpenAI, Swashbuckle (dev only) ;
      Tests ← NSubstitute, FluentAssertions, Bogus, Microsoft.AspNetCore.Mvc.Testing.
- [ ] 🧪 **T0.4** `dotnet build src/backend/NetJournal.sln` vert.

## Phase 1 — Schéma DB + repositories (TDD)

- [ ] 🔴🟢 **T1.1** `docker/init-db.sql` : ajouter `market_provider`, `market_instrument`,
      `market_quote`, `market_collection_run`, `market_article` (colonnes exactes spec §3,
      contraintes `UNIQUE(provider_id,symbol)`, `UNIQUE(instrument_id,quote_date)`,
      `UNIQUE(topic_key,language)`, index `idx_market_quote_instrument_date`,
      `idx_market_instrument_kind_country`) + mirror identique dans `k8s/10-postgres.yaml`.
- [ ] 🟢 **T1.2** `docker/seed-market.sql` : 6 providers vérifiés `enabled=true` avec
      quotas vérifiés (§1) + 5 placeholders `enabled=false` ; instruments = liste bornée
      par quotas (aggregate §1.1) : actions big-cap par continent/pays, indices mondiaux
      (^GSPC, ^IXIC, ^FCHI, ^GDAXI, ^FTSE, ^N225, ^HSI…), commodities (BZ, CL via EODHD ;
      XAU, XAG via Frankfurter). Assignation provider par instrument conforme §1.2.
- [ ] 🔴 **T1.3** Tests repositories (Integration, Testcontainers Postgres — pattern
      `NetJournal.Shared.Integration.Tests`) : CRUD provider/instrument, upsert quote
      idempotent `ON CONFLICT DO UPDATE`, run row lifecycle, article `UNIQUE(topic,lang)`,
      requêtes quota (used-day/used-month), sélection `next_attempt_at` échue.
- [ ] 🟢 **T1.4** Wrappers Dapper dans `Infrastructure/Repositories` (aucun `Npgsql`
      hors wrappers — I1) + interfaces dans `Domain/Abstractions` du projet Market.
- [ ] 🧪 **T1.5** `dotnet test src/backend/NetJournal.Market.Integration.Tests` vert ;
      récréer le volume `pgdata` en dev (init-db relu) — commentaire rappel dans le commit.

## Phase 2 — Providers (wrappers tiers confinés)

- [ ] 🔴 **T2.1** Tests unitaires par provider (NSubstitute sur `HttpMessageHandler` /
      `IHttpClientFactory` ; **aucun appel réseau live**) : parsing quote → record
      `MarketQuote` ; 429 → exception typée avec délai serveur ; quota épuisé → message
      clair ; Bogus pour les fixtures JSON.
- [ ] 🟢 **T2.2** `IMarketDataProvider` + 6 wrappers (`Infrastructure/Market/Providers`) :
      Frankfurter (`api.frankfurter.dev/v2`, XAU/XAG, sans clé), EODHD (clé
      `EODHD_API_KEY`), Twelve Data (clé, 8/min), Alpha Vantage (clé, 25/j), Tiingo (clé,
      1000/j/50/h), Marketstack (clé, 100/mo). `HttpClient` per-instance + UA honnête
      (pattern `SourceHttp`). Factory `MarketDataProviderFactory` par `provider.name`.
- [ ] 🧪 **T2.3** `dotnet test src/backend/NetJournal.Market.Unit.Tests` vert.
      Note context7 : docs OpenAI SDK / Frankfurter v2 vérifiées avant d'écrire les
      wrappers (règle CLAUDE.md « You have to use context7 »).

## Phase 3 — Ordonnanceur de collecte (`collect` mode)

- [ ] 🔴 **T3.1** Tests unitaires (handler, cap dans la commande — décision #7) :
      autorisation par plateforme (quota jour/mois restant > 0), plateforme non
      autorisée = **zéro requête** + raison dans la run row, instruments échus
      (`next_attempt_at`, `fetch_frequency`), fan-out borné (`MaxParallelFetches`),
      isolation per-instrument (un 429 ne bloque ni un autre instrument ni une autre
      plateforme), cooldown persisté sans `Task.Delay` dans le run, upsert idempotent,
      clôture run (`succeeded`/`partial`/`failed`).
- [ ] 🟢 **T3.2** `Application/Handlers/CollectMarketHandler` + `CollectMarketCommand` ;
      `Worker/MarketCollectWorker` (une passe, puis exit — décision #2) ; pacing
      `rate_per_min` (gap = 60/rate secondes) **dans** la tâche provider.
- [ ] 🟢 **T3.3** `Program.cs` : branchement `Market:RunMode` (collect → host run-once →
      exit code ; api → WebApplication) + DI (repositories, providers factory, dispatcher,
      `AddCQRS`).
- [ ] 🧪 **T3.4** Tests d'intégration : passe `collect` complète contre Testcontainers +
      provider factice → quotes en DB, run row fermée, re-run = 0 doublon.
      `dotnet test src/backend/` vert.

## Phase 4 — API de management (`api` mode)

- [ ] 🔴 **T4.1** Tests (pattern `NetJournal.Search.Integration.Tests` /
      `Mvc.Testing`) : CRUD `/api/market/providers` + `/api/market/instruments`
      (ValidationFilter FluentValidation sur écritures), `GET .../quotes?from&to`,
      `GET /api/market/runs`, `POST /api/market/instruments/{id}/test` (un fetch live —
      désactivé en test via factory factice), `POST /api/market/collect/trigger`,
      auth `X-API-Key` hors Development / ouverte en Development (décision #10).
- [ ] 🟢 **T4.2** Endpoints minimal-API + handlers dispatcher + middleware API-key
      (copie du pattern Search, fixed-time compare) + CORS `Market:Cors__AllowedOrigins`
      + Swagger dev-only.
- [ ] 🧪 **T4.3** `dotnet test src/backend/` vert ; smoke local :
      `Market:RunMode=api dotnet run` + `curl` CRUD.

## Phase 5 — Articles IA bilingues (`articles` mode)

- [ ] 🔴 **T5.1** Tests unitaires avec `ILlmClient` factice : sélection candidats
      (|variation| ≥ `MinChangePct`, commodities/indices d'abord), contexte = historique
      30 j + articles news correspondants (metadata/title), **deux passes** FR + EN
      (même `topic_key`, prompts natifs par langue), persistance `draft` + provenance
      (`instruments`, `news_refs`), idempotence `UNIQUE(topic_key,language)`, flag
      « chiffres non traçables » quand un nombre du corps n'existe pas dans le contexte
      (aide à la revue, pas une garantie), échec LLM → run `partial`, jamais de publish
      automatique.
- [ ] 🟢 **T5.2** `Application/Handlers/GenerateMarketArticlesHandler` + prompts FR/EN
      (règle absolue : uniquement les chiffres/titres fournis ; disclaimer non-conseil
      financier obligatoire) + `Infrastructure/Llm/LlmClient` (OpenAI SDK, `Llm:*`,
      text mode, retry output vide) + `Worker/MarketArticlesWorker` (run-once exit).
- [ ] 🟢 **T5.3** Endpoints revue : `GET /api/market/articles`,
      `POST /api/market/articles/{id}/publish|reject`.
- [ ] 🧪 **T5.4** `dotnet test src/backend/` vert. **Spike qualité** (décision utilisateur
      acceptée) : générer 2–3 échantillons Brent/XAU via LM Studio local, revue utilisateur
      avant de câbler le CronJob en prod.

## Phase 6 — Admin app `market-admin` (Angular 21)

- [ ] 🟢 **T6.1** Scaffold décision #11 : `npx @angular/cli@21 new netjournal-market-admin`
      dans `src/frontend/` ; builder vitest (`@angular/build:unit-test`) copié de
      netjournal-app ; aliases `@core/*` `@shared/*` ; environments dev
      (`apiBaseUrl: http://localhost:5001` — port Market à figer en T4) / prod `''`.
- [ ] 🔴🟢 **T6.2** Services core (`MarketApiService`, interceptors erreur — pattern
      netjournal-app) + pages : Providers (quotas éditables), Instruments (filtres
      kind/continent/pays, toggle enabled, test-fetch), Quotes (table/chart par
      instrument), Runs, Articles (revue draft → publish/reject, **onglets FR/EN** par
      topic). Specs vitest par composant/service (Bogus fixtures).
- [ ] 🧪 **T6.3** `npm run test:unit --prefix src/frontend/netjournal-market-admin` vert.

## Phase 7 — Déploiement (docker, k8s, crons, pipeline)

- [ ] 🟢 **T7.1** `docker/Market.Dockerfile` (pattern Collector.Dockerfile : restore
      Shared+Market, publish, `ENTRYPOINT ["dotnet","NetJournal.Market.dll"]`) +
      `docker/MarketAdmin.Dockerfile` (pattern frontend.Dockerfile : node:22-alpine →
      nginx:alpine, `dist/netjournal-market-admin/browser`, nginx.conf + entrypoint
      réutilisés).
- [ ] 🟢 **T7.2** `k8s/24-market.yaml` (Deployment `market`, `Market__RUNMODE=api`,
      envFrom configMap+secrets, resources comme 22-collector) ; `k8s/25-market-cronjobs.yaml`
      (`market-collect` `*/20 * * * *` + `market-articles` `0 6 * * *`, `OnFailure`,
      `Forbid`, history 3, même image) ; `k8s/26-market-admin.yaml` (Deployment+Service
      `market-admin`, pattern 23-frontend).
- [ ] 🟢 **T7.3** `k8s/01-configmap.yaml` : `MARKET__ARTICLES__MINCHANGEPCT=2`,
      `MARKET__ARTICLES__LANGUAGES=fr,en`, `MARKET__MAXPARALLELFETCHES` (prod >1 ; dev 1
      via appsettings) + clés Market si besoin.
- [ ] 🟢 **T7.4** `scripts/provision-k8s-secrets.sh` : prompts + lignes env pour
      `EODHD_API_KEY`, `TWELVEDATA_API_KEY`, `ALPHAVANTAGE_API_KEY`, `TIINGO_API_KEY`,
      `MARKETSTACK_API_KEY` (valeurs vides autorisées = provider désactivé) ; `k8s/SECRETS.md`
      mis à jour. **Jamais** de clé en DB (seulement le nom de variable — spec §3).
- [ ] 🟢 **T7.5** `azure-pipelines.yml` : `build_push market docker/Market.Dockerfile` +
      `build_push market-admin docker/MarketAdmin.Dockerfile` (« Build & push 6 images ») ;
      boucle secret-gate déploy étendue avec les clés providers seedés `enabled=true` ;
      `sed` tag-pinning `netjournal-market` + `netjournal-market-admin` ;
      `rollout status deployment/market` ; nouveau job **E2E-Market** (Phase 8) dans
      l'étape Test après Backend/Frontend, timeout 15 min.
- [ ] 🧪 **T7.6** `kubectl apply --dry-run=client -f k8s/` vert (si kubeconfig dispo) ;
      sinon relecture croisée yaml ↔ pipeline.

## Phase 8 — E2E-Market + validation bout-en-bout

- [ ] 🟢 **T8.1** `docker-compose.market.e2e.yml` : postgres (init-db + seed appliqués) +
      `market` (api) + `market-admin` (nginx) + job `e2e-market-tests` (script bash :
      attendre santé API, assertions CRUD provider/instrument via curl, `GET /runs`,
      admin sert `index.html`) — **aucun appel provider live, aucun LLM** (décision #8).
- [ ] 🟢 **T8.2** `scripts/run-e2e-market.sh` (pattern `run-e2e-collector.sh`) + job
      pipeline branché (T7.5).
- [ ] 🧪 **T8.3** Local : `docker compose -f docker-compose.market.e2e.yml run --rm
      e2e-market-tests` vert ; `dotnet test src/backend/` complet vert ;
      `npm run test:unit` ×2 vert.

## Phase 9 — Sync docs (SDD step 4)

- [ ] 🟢 **T9.1** Spec → statut `APPROVED — IMPLEMENTED` (date) ; plan → `EXECUTÉ` +
      résultat des suites.
- [ ] 🟢 **T9.2** `2026-12-15-system-reality-spec.md` : ajouter NetJournal.Market +
      market-admin aux services/contrats/schéma (la reality-spec doit redevenir vraie) ;
      corrigé si divergence trouvée en implémentation (règle SDD §1.4).
- [ ] 🟢 **T9.3** Commit final : `feat(market): market intelligence — collection, admin
      API, bilingual AI articles, deployment (spec 2026-12-15)`.

---

## Risques & gardes-fous

- **Quotas vérifiés aujourd'hui seulement** — tout provider non vérifié reste
  `enabled=false` ; l'activation exige une revérification page provider (anti-hallucination).
- **gpt-oss-20b** : qualité d'articles inconnue → spike T5.4 **avant** CronJob prod.
- **EODHD 20/j** : la liste globale rotate sur plusieurs jours — attendu, pas un bug ;
  visible via `market_collection_run` + admin.
- **Pas de migrations** : schéma = `init-db.sql` + mirror k8s ; volume `pgdata` existant
  à récréer en dev (limite documentée).
- **Clés API** : jamais dans le repo ni la DB ; `provision-k8s-secrets.sh` interactif,
  manifest `02-secrets.local.yaml` chmod 600 hors git (existant).