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
- E2E-Market local : `docker compose -f docker-compose.e2e.full.yml --profile market run --rm verify`
- Smoke dev : `docker compose -f docker-compose.dev.yml up` + `Market:RunMode=api` local

---

## Phase 0 — Cadrage (≈ 15 min)

- [x] ✅ **T0.1** `git status` propre ; committer spec + plan :
      `docs: market-intelligence design + implementation plan (SDD steps 1-2)`.
- [x] ✅ **T0.2** Relire spec §9 (decisions log) + décisions lockées ci-dessus.
- [x] 🔴 **T0.3** Créer les 3 projets + sln :
      `dotnet new web -n NetJournal.Market -o src/backend/NetJournal.Market` ;
      `dotnet new xunit` ×2 (Unit/Integration Tests) ; `dotnet sln add` ×3 ;
      références : Market → Shared ; Tests → Market (+ Shared).
      Packages (latest, via CLI) : Market ← OpenAI, Swashbuckle (dev only) ;
      Tests ← NSubstitute, FluentAssertions, Bogus, Microsoft.AspNetCore.Mvc.Testing.
- [x] 🧪 **T0.4** `dotnet build src/backend/NetJournal.sln` vert.

## Phase 1 — Schéma DB + repositories (TDD)

- [x] 🔴🟢 **T1.1** `docker/init-db.sql` : ajouter `market_provider`, `market_instrument`,
      `market_quote`, `market_collection_run`, `market_article` (colonnes exactes spec §3,
      contraintes `UNIQUE(provider_id,symbol)`, `UNIQUE(instrument_id,quote_date)`,
      `UNIQUE(topic_key,language)`, index `idx_market_quote_instrument_date`,
      `idx_market_instrument_kind_country`) + mirror identique dans `k8s/10-postgres.yaml`.
- [x] 🟢 **T1.2** `docker/seed-market.sql` : 6 providers vérifiés `enabled=true` avec
      quotas vérifiés (§1) + 5 placeholders `enabled=false` ; instruments = liste bornée
      par quotas (aggregate §1.1) : actions big-cap par continent/pays, indices mondiaux
      (^GSPC, ^IXIC, ^FCHI, ^GDAXI, ^FTSE, ^N225, ^HSI…), commodities (BZ, CL via EODHD ;
      XAU, XAG via Frankfurter). Assignation provider par instrument conforme §1.2.
- [x] 🔴 **T1.3** Tests repositories (Integration, Testcontainers Postgres — pattern
      `NetJournal.Shared.Integration.Tests`) : CRUD provider/instrument, upsert quote
      idempotent `ON CONFLICT DO UPDATE`, run row lifecycle, article `UNIQUE(topic,lang)`,
      requêtes quota (used-day/used-month), sélection `next_attempt_at` échue.
- [x] 🟢 **T1.4** Wrappers Dapper dans `Infrastructure/Repositories` (aucun `Npgsql`
      hors wrappers — I1) + interfaces dans `Domain/Abstractions` du projet Market.
- [x] 🧪 **T1.5** `dotnet test src/backend/NetJournal.Market.Integration.Tests` vert ;
      récréer le volume `pgdata` en dev (init-db relu) — commentaire rappel dans le commit.
      **Fait** : 29 tests integration verts. **Non fait** : le volume `pgdata` local n'a pas
      été recréé — `docker/seed-market.sql` + le nouveau DDL ne sont donc pas encore appliqués
      sur la base de dev. À faire avant le premier `collect` réel.

## Phase 2 — Providers (wrappers tiers confinés)

- [x] 🔴 **T2.1** Tests unitaires par provider (NSubstitute sur `HttpMessageHandler` /
      `IHttpClientFactory` ; **aucun appel réseau live**) : parsing quote → record
      `MarketQuote` ; 429 → exception typée avec délai serveur ; quota épuisé → message
      clair ; Bogus pour les fixtures JSON.
- [x] 🟢 **T2.2** `IMarketDataProvider` + 6 wrappers (`Infrastructure/Market/Providers`) :
      Frankfurter (`api.frankfurter.dev/v2`, XAU/XAG, sans clé), EODHD (clé
      `EODHD_API_KEY`), Twelve Data (clé, 8/min), Alpha Vantage (clé, 25/j), Tiingo (clé,
      1000/j/50/h), Marketstack (clé, 100/mo). `HttpClient` per-instance + UA honnête
      (pattern `SourceHttp`). Factory `MarketDataProviderFactory` par `provider.name`.
- [x] 🧪 **T2.3** `dotnet test src/backend/NetJournal.Market.Unit.Tests` vert.
      Note context7 : docs OpenAI SDK / Frankfurter v2 vérifiées avant d'écrire les
      wrappers (règle CLAUDE.md « You have to use context7 »).

## Phase 3 — Ordonnanceur de collecte (`collect` mode)

- [x] 🔴 **T3.1** Tests unitaires (handler, cap dans la commande — décision #7) :
      autorisation par plateforme (quota jour/mois restant > 0), plateforme non
      autorisée = **zéro requête** + raison dans la run row, instruments échus
      (`next_attempt_at`, `fetch_frequency`), fan-out borné (`MaxParallelFetches`),
      isolation per-instrument (un 429 ne bloque ni un autre instrument ni une autre
      plateforme), cooldown persisté sans `Task.Delay` dans le run, upsert idempotent,
      clôture run (`succeeded`/`partial`/`failed`).
- [x] 🟢 **T3.2** `Application/Handlers/CollectMarketHandler` + `CollectMarketCommand` ;
      `Worker/MarketCollectWorker` (une passe, puis exit — décision #2) ; pacing
      `rate_per_min` (gap = 60/rate secondes) **dans** la tâche provider.
- [x] 🟢 **T3.3** `Program.cs` : branchement `Market:RunMode` (collect → host run-once →
      exit code ; api → WebApplication) + DI (repositories, providers factory, dispatcher,
      `AddCQRS`).
- [x] 🧪 **T3.4** Tests d'intégration : passe `collect` complète contre Testcontainers +
      provider factice → quotes en DB, run row fermée, re-run = 0 doublon.
      `dotnet test src/backend/` vert.

> **Correctif post-plan (2026-12-18) — heures de marché par instrument.** Bug constaté en
> live : la passe de 09:54 UTC stockait le snapshot intraday comme `close` du jour pour les
> instruments européens/asiens encore ouverts, et `NextAttemptAt = fetchedAt + 24h` verrouillait
> la ligne jusqu'au lendemain — la vraie clôture n'était jamais écrite (corrompt la règle
> candidats T5.4 `|close−prev_close| ≥ 2%`). Fix : colonnes `market_tz` (zone IANA) +
> `market_close` (heure locale) sur `market_instrument`, gérées par le seed et **exclues de
> l'UPDATE admin** ; le handler ne collecte plus un instrument tant que sa session n'est pas
> finale (close + lag de publication `Market:EodPublishLagMinutes`, défaut 15 min — **hypothèse,
> pas une latence mesurée**) et réarme `next_attempt_at` sur l'instant prêt suivant au lieu du
> +24h aveugle. Zone inconnue = non gaté (jamais deviner). XAU/XAG (référence ECB idempotente)
> et BZ.F/CL.F (horaires CME non vérifiés) laissés non gatés. Vérifié live : passe 10:51 UTC =
> 3 collectés (Asie, sessions finies), 20 sautés, réarmés 16:45/21:15 UTC ; 14 lignes
> intraday corrompues du 12-18 supprimées, Asie re-collectée (valeurs identiques — étaient
> post-clôture). Tests : 61 unitaires + 32 intégration verts.

## Phase 4 — API de management (`api` mode)

- [x] 🔴 **T4.1** Tests (pattern `NetJournal.Search.Integration.Tests` /
      `Mvc.Testing`) : CRUD `/api/market/providers` + `/api/market/instruments`
      (ValidationFilter FluentValidation sur écritures), `GET .../quotes?from&to`,
      `GET /api/market/runs`, `POST /api/market/instruments/{id}/test` (un fetch live —
      désactivé en test via factory factice), `POST /api/market/collect/trigger`,
      auth `X-API-Key` hors Development / ouverte en Development (décision #10).
- [x] 🟢 **T4.2** Endpoints minimal-API + handlers dispatcher + middleware API-key
      (copie du pattern Search, fixed-time compare) + CORS `Market:Cors__AllowedOrigins`
      + Swagger dev-only.
- [x] 🧪 **T4.3** `dotnet test src/backend/` vert ; smoke local :
      `Market:RunMode=api dotnet run` + `curl` CRUD.
      **Fait** : suite complète verte (9 suites, 0 échec). **Non fait** : le smoke local
      `dotnet run` + `curl` n'a pas été exécuté (couvre par les 4 tests
      `MarketApiTests` via `Mvc.Testing`, mais pas sur un hôte réel).

## Phase 5 — Articles IA bilingues (`articles` mode)

- [x] 🔴 **T5.1** Tests unitaires avec `ILlmClient` factice : sélection candidats
      (|variation| ≥ `MinChangePct`, commodities/indices d'abord), contexte = historique
      30 j + articles news correspondants (metadata/title), **deux passes** FR + EN
      (même `topic_key`, prompts natifs par langue), persistance `draft` + provenance
      (`instruments`, `news_refs`), idempotence `UNIQUE(topic_key,language)`, flag
      « chiffres non traçables » quand un nombre du corps n'existe pas dans le contexte
      (aide à la revue, pas une garantie), échec LLM → run `partial`, jamais de publish
      automatique.
- [x] 🟢 **T5.2** `Application/Handlers/GenerateMarketArticlesHandler` + prompts FR/EN
      (règle absolue : uniquement les chiffres/titres fournis ; disclaimer non-conseil
      financier obligatoire) + `Infrastructure/Llm/LlmClient` (OpenAI SDK, `Llm:*`,
      text mode, retry output vide) + `Worker/MarketArticlesWorker` (run-once exit).
- [x] 🟢 **T5.3** Endpoints revue : `GET /api/market/articles`,
      `POST /api/market/articles/{id}/publish|reject`.
- [ ] 🧪 **T5.4** `dotnet test src/backend/` vert. **Spike qualité** (décision utilisateur
      acceptée) : générer 2–3 échantillons Brent/XAU via LM Studio local, revue utilisateur
      avant de câbler le CronJob en prod.
      **Fait** : suite verte (225 tests, 0 échec), 13 tests unitaires articles ajoutés.
      **Non fait** : le spike LM Studio — aucun échantillon généré, aucun revu. **Bloquant**
      avant le CronJob prod.
      **Mis à jour 2026-12-21** : `dotnet test src/backend/` relancé → **321 tests, 0 échec**
      sur 9 suites (Market.Unit 122). `npm run test:unit` frontend → **120 tests, 0 échec**.
      Le spike reste **non fait au sens strict** (pas de revue échantillon par échantillon),
      mais des notes ont été produites via la console admin les 20–21/12 — c'est précisément
      de ces échantillons que sont sortis les défauts corrigés depuis (source obligatoire,
      section « pourquoi », GDELT en repli).
      Note d'implémentation : le client LLM Market est `IMarketArticleWriter` /
      `LlmArticleWriter` (text → texte), **pas** une promotion de l'`ILlmClient` de
      l'Annotator — celui-ci parses un JSON d'entités et n'est pas réutilisable ici.

## Phase 6 — Admin app `market-admin` (Angular 21)

- [x] 🟢 **T6.1** Scaffold décision #11 : `npx @angular/cli@21 new netjournal-market-admin`
      dans `src/frontend/` ; builder vitest (`@angular/build:unit-test`) copié de
      netjournal-app ; aliases `@core/*` `@shared/*` ; environments dev
      (`apiBaseUrl: http://localhost:5001` — port Market à figer en T4) / prod `''`.
      **Fait 2026-12-17** (+ compléments : `zone.js`, `@angular/platform-browser-dynamic`,
      `@types/jasmine` ajoutés — requis par le setup vitest copié ; `runnerConfig:
      vitest.config.ts` + `tsConfig` manquants dans la cible `test` d'angular.json,
      sans quoi `ng test` n'exécutait pas `src/test.ts` ; `src/test.ts` +
      `src/test-shim.ts` copiés de netjournal-app).
- [x] 🔴🟢 **T6.2** Services core (`MarketApiService`, interceptors erreur — pattern
      netjournal-app) + pages : Providers (quotas éditables), Instruments (filtres
      kind/continent/pays, toggle enabled, test-fetch), Quotes (table/chart par
      instrument), Runs, Articles (revue draft → publish/reject, **onglets FR/EN** par
      topic). Specs vitest par composant/service (Bogus fixtures).
      **Fait 2026-12-17** — `MarketApiService` realigné sur le contrat backend réel
      (quotes sous `/instruments/{id}/quotes`, articles sans filtre status, champs
      `body`/`finishedAt`/`quotesWritten`…), pages instruments/quotes/runs créées,
      articles réécrit (onglets FR/EN par topic, CKEditor 5 v49 `licenseKey: 'GPL'`,
      imports corrigés), error interceptor copié, `provideHttpClient` branché.
      **Écarts assumés** : Quotes = table seule (pas de chart — pas de librairie de
      charting choisie) ; `PUT /api/market/articles/{id}` et l'endpoint d'export
      DOCX/PDF **n'existent pas côté backend** (CKEDITOR_SETUP.md étapes 4-5, à faire —
      Save 404 en l'état) ; `app.spec.ts` du scaffold supprimé (templateUrl externe
      non résolvable en JIT vitest — même sort que netjournal-app, validation
      utilisateur explicite).
      **MàJ 2026-12-18** : l'édition inline est remplacée par une **modale de revue**
      (`ArticleEditDialogComponent` — onglets Edit CKEditor / Preview) ouverte par le
      bouton Edit de la carte draft ; l'export DOCX/PDF est **côté client**
      (netjournal-app), hors périmètre market-admin (décision utilisateur). La modale
      n'a pas de spec propre (template CKEditor non rendu en vitest) — le chemin Save
      est couvert par la spec `MarketApiService.updateArticle`.
- [x] 🧪 **T6.3** `npm run test:unit --prefix src/frontend/netjournal-market-admin` vert.
      **Vérifié 2026-12-17** : 8 fichiers / **26 tests, 0 échec** (service API,
      5 composants, interceptor) ; `ng build` development vert.

## Phase 7 — Déploiement (docker, k8s, crons, pipeline)

- [ ] 🟢 **T7.1** `docker/Market.Dockerfile` (pattern Collector.Dockerfile : restore
      Shared+Market, publish, `ENTRYPOINT ["dotnet","NetJournal.Market.dll"]`) +
      `docker/MarketAdmin.Dockerfile` (pattern frontend.Dockerfile : node:22-alpine →
      nginx:alpine, `dist/netjournal-market-admin/browser`, nginx.conf + entrypoint
      réutilisés).
      **Fait** : `docker/Market.Dockerfile` (image `ghcr.io/bbedis/netjournal-market` ;
      les 3 runmodes `collect`/`articles`/`api` partagent ce tag).
      **Non fait** : `docker/MarketAdmin.Dockerfile`. En dev, `market-admin` tourne en
      `node:22-alpine` + `ng serve` sur volume monté (docker-compose.dev.yml) — correct en
      local, **pas** une image de production.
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

- [x] 🟢 **T8.0** Stack **dev** sans k8s (demande utilisateur 2026-12-16) :
      `docker-compose.market.dev.yml` = postgres 17 (init-db + seed) + `market-api`
      (`MARKET__RUNMODE=api`, port **5001**) + `market-collect` (boucle dév via
      `Market:PollingIntervalMinutes`, défaut 20 min) + `market-articles` (profile
      `articles`, à la demande, LM Studio via `host.docker.internal`).
      Volume `market_pgdata` **distinct** de `pgdata` : les deux fichiers partagent le même
      projet compose, un volume de même nom serait partagé.

      *(**Remplacé 2026-12-20 par T8.9** : ce fichier a été supprimé et ces services fusionnés
      dans les stacks NetJournal. La raison donnée ici — deux projets compose qui se marchent
      sur le postgres — a disparu par la fusion : il n'y a plus qu'un seul projet.)*
- [x] 🟢 **T8.0b** `MarketCollectWorker` / `MarketArticlesWorker` : appel de
      `IHostApplicationLifetime.StopApplication()` manquant — le worker loggeait puis
      laissait l'hôte vivant, donc un pod CronJob `collect` ne se terminait jamais et
      `Forbid` bloquait tous les runs suivants. Corrigé + 3 tests
      (`MarketCollectWorkerTests`). Ajout au même titre de `Market:PollingIntervalMinutes`
      (0/non défini = une passe puis exit = contrat CronJob ; > 0 = boucle dév, même forme que
      `Collector:PollingIntervalMinutes`).
- [x] 🟢 **T8.1** `docker-compose.market.e2e.yml` : postgres (init-db + seed appliqués) +
      `market` (api) + job `verify` (script sh : attendre santé API, assertions CRUD
      provider via curl + `GET /runs` + `GET /articles`) — **aucun appel provider live,
      aucun LLM** (décision #8).
      **Écart assumé** : pas de `market-admin` (nginx) ni d'assertion `index.html`.
      **Mis à jour 2026-12-21** : l'app admin existe (Phase 6) mais n'est toujours pas
      asserted ici — elle n'a pas d'image de production (T7.1) ni de spec Cypress propre.
      Elle est vérifiée à la main sur `docker-compose.dev.yml` (:4201).
      **Mis à jour 2026-12-23** : ce fichier compose est **supprimé** — le job `verify` a
      été déplacé dans `docker-compose.e2e.full.yml` sous `profiles: ["market"]`.
- [x] 🟢 **T8.2** `scripts/run-e2e-market.sh` (pattern `run-e2e-collector.sh`) +
      `scripts/verify-market-e2e.sh` + job pipeline branché (T7.5).
      **Supprimé 2026-12-23** : `run-e2e-market.sh` partis avec le fichier compose ;
      `verify-market-e2e.sh` (les assertions) est conservé, appelable via
      `docker compose -f docker-compose.e2e.full.yml --profile market run --rm verify`.
      **Fait** : les deux scripts (syntaxe vérifiée). **Non fait** : le branchement du job
      pipeline (T7.5). **Mis à jour 2026-12-21** : `azure-pipelines.yml` ne contient toujours
      aucune référence à market (0 occurrence) — la Phase 7 reste à faire, mais
      `docker/Market.Dockerfile` existe désormais (T7.1 partiel).
- [x] 🧪 **T8.3** Local : `./scripts/run-e2e-market.sh` vert ; `dotnet test src/backend/`
      complet vert ; `npm run test:unit` ×2 vert.
      **Vérifié 2026-12-16** : `run-e2e-market.sh` → **12/12 assertions ok**, exit 0
      (root, seed frankfurter/tiingo/XAU, `GET /runs` + `/articles` 200, POST invalide 400,
      CRUD provider 201/200/204/404). Seed réel : `INSERT 0 6` providers, `INSERT 0 5`
      placeholders, `INSERT 0 27` instruments.
      `dotnet test src/backend/` relancé **après** le fix `StopApplication` : 9 suites,
      **228 tests, 0 échec** (Market.Unit 47, Market.Integration 29).
      `npm run test:unit` ×2 : **non applicable** — aucune app Angular Market n'existe
      encore (Phase 6).

- [x] 🟢 **T8.4** Révérité des providers en usage **gratuit** (demande utilisateur
      2026-12-16 : « make sure that in free usage we could have all what we need »).
      Couverture vérifiée sur les pages tarif de chaque provider **et** par appel live
      (clés du dépôt `.env`, gitignored) — pas seulement depuis la documentation :

      | Classe | Sources qui marchent en gratuit |
      |---|---|
      | Indices mondiaux | EODHD `.INDX`, Yahoo (8/8), FMP (6/8) |
      | Pétrole (Brent/WTI) | Yahoo (`BZ=F`, `CL=F`) ; EODHD = endpoint séparé à 5 appels |
      | Métaux | Frankfurter (taux inversé), Yahoo (`GC=F`, `SI=F`) |
      | Actions US | Tiingo, Yahoo, Polygon, Finnhub, Marketstack, FMP, Alpha Vantage |
      | Actions non-US | EODHD (`.PA` vérifié), Yahoo (9/9) |

      Écartés : **Stooq** (défi JavaScript proof-of-work, inexploitable), **Alpha Vantage**
      pour le non-US (rend `LVMHF`/`HSBC` ADR au lieu des listings Paris/Londres ; indices
      premium), **Finnhub**/**Polygon**/**Marketstack** en non-US et indices (US uniquement).

      Corrigé au passage :
      1. **Frankfurter n'inversait pas les métaux** — il renvoie des *onces par USD*
         (`0.00027118` XAU/USD = 3687,86 USD/oz). `market_quote.close` contenait un nombre
         sous-unitaire. Inversé dans `FrankfurterDataProvider` + 2 tests.
      2. **Le compteur de quota comptait les citations, pas les appels** — un 404 ou un 429
         coûtait malgré tout l'appel au provider (EODHD facture les 404) sans être vu.
         Nouvelle table `market_provider_usage` (appels par provider par jour GMT), incémentée
         **avant** la requête. `IMarketQuoteRepository.CountCollectedSinceAsync` conservé
         (testé au niveau repository) mais n'est plus la source du gate.
      3. **Chaîne de fallback par instrument** — nouvelle table
         `market_instrument_source(instrument_id, provider_id, provider_symbol, position)`.
         `provider_symbol` est par ligne car le même instrument n'est pas orthographié pareil
         partout (`GSPC.INDX` vs `^GSPC`). `CollectMarketHandler` parcourt la chaîne position
         par position : un provider désactivé / sans quota / en échec passe la main au
         suivant au lieu de perdre la citation du jour.
      4. **Yahoo + FMP** ajoutés comme wrappers (`YahooDataProvider`, `FmpDataProvider`) ;
         EODHD ré-orienté sur `.INDX` ; pétrole déplacé vers Yahoo (EODHD repasse à 8/20).

      Vérifié : `dotnet test src/backend/` → 9 suites, **238 tests, 0 échec** ; volume dev
      recréé → 7 tables `market_*`, 27 instruments, **60 lignes de chaîne**.

- [x] 🧪 **T8.5** **Vérification EODHD — FAIT 2026-12-17** (appels live, cours de clôture
      du jour) : `IXIC / DJI / FCHI / GDAXI / N225 / HSI .INDX` + `TTE.PA`, `SAP.XETRA`,
      `HSBA.LSE`, `RR.LSE` → données retournées. **`FTSE.INDX` : symbole accepté mais
      ZÉRO ligne** sur toutes les périodes essayées (free tier) ; l'endpoint search
      n'indexe aucun code `.INDX`, orthographe correcte inconnue. **EODHD retiré de la
      chaîne `^FTSE`** (yahoo 8/8 vérifié T8.4 en position 0, fmp en 1) — seed
      `docker/seed-market.sql` + volume dev `market_pgdata` corrigés (DELETE 1,
      renumérotation vérifiée par SELECT). Chaîne EODHD restante : vérifiée.

- [x] 🟠 **T8.6** **Correction I2 — aucune commande ni requête en paramètre d'endpoint.**
      Les 4 routes CRUD Market liaient directement `CreateProviderCommand` /
      `UpdateProviderCommand` / `CreateInstrumentCommand` / `UpdateInstrumentCommand` dans
      leur signature : le contrat HTTP **était** la forme de la commande, donc renommer une
      commande cassait l'API. Violation de la règle CLAUDE.md / SPEC.md I2.
      Correctif (même forme que `ArticleSearchRequest` côté Search) :
      - nouveau `Application/MarketRequests.cs` → `ProviderRequest`, `InstrumentRequest` ;
      - `Validators/MarketValidators.cs` : 2 validateurs sur les DTO (au lieu de 4 sur les
        commandes — create et update ont les mêmes règles, l'Id vient de la route) ;
      - `Program.cs` : les 4 routes construisent la commande à l'intérieur,
        `ValidationFilter<ProviderRequest>` / `ValidationFilter<InstrumentRequest>` ;
        `AddValidatorsFromAssembly(typeof(ProviderRequestValidator)...)`.

      Vérifié : `dotnet build` 0 erreur ; `dotnet test src/backend/` → 9 suites,
      **238 tests, 0 échec** (inchangé — les tests API postent du JSON anonyme, le binding
      DTO est équivalent).

- [x] 🟠 **T8.7** **Audit k8s/compose complet (tous services, pas seulement Market) +
      correctifs.** Demandé par l'utilisateur : « check all k8s for all NetJournal not just
      market ». Lecture seule d'abord, puis correctifs des bugs uniquement — **aucune**
      fonctionnalité de phase 6/7 n'a été ajoutée.

      **Bugs corrigés :**
      1. `k8s/10-postgres.yaml` : `market_provider_usage` + `market_instrument_source`
         absentes (ajoutées au `docker/init-db.sql` le 2026-12-16 avec la chaîne de fallback
         et le compteur de quotas) → sur un cluster, la passe `collect` aurait échoué à la
         première recherche de chaîne.
      2. `k8s/10-postgres.yaml` : `source_cache` **jamais** présente (pré-existant, hors
         Market) → le fetch conditionnel du Collector n'avait aucune table sur k8s.
         Les 9 tables + tous les index sont maintenant identiques aux deux fichiers
         (vérifié par normalisation + diff).
      3. `docker-compose.market.dev.yml` : `Market__Cors__AllowedOrigins=<url>` — **deux**
         erreurs : préfixe `Market:` inexistant (le code lit `Cors:AllowedOrigins`) **et**
         forme scalaire, qui bind à un `string[]` **vide**. Corrigé en
         `Cors__AllowedOrigins__0=http://localhost:4200`.
      4. `docker-compose.market.dev.yml` : 5 clés provider passées alors que le seed active
         **6** providers à clé — `FMP_API_KEY` manquait.
      5. Commentaire périmé « the five market_* tables » → plus de compteur codé en dur.

      **Nouveau test (garde) :** `NetJournal.Market.Unit.Tests/Infrastructure/CorsConfigurationTests.cs`
      — 3 cas pilotant le **vrai** provider `AddEnvironmentVariables` (`AddInMemoryCollection`
      stocke les clés littéralement et ne prouverait rien) : la forme scalaire ne bind pas,
      la forme indexée bind, le préfixe `Market:` n'atteint pas la section.

      **Constaté, NON corrigé (décision utilisateur requise) :**
      - le configmap prod porte **40** des **48** flux dev (8 manquants : lemonde, bfmtv,
        franceinfo ×2, cnbc, yahoo-finance AAPL, ft.com, investing.com) — drop volontaire ou
        dérive, **inconnu** ;
      - `scripts/provision-k8s-secrets.sh` ne provisionne **aucune** clé de provider market ;
      - Search n'a **aucun** origin CORS en prod (`appsettings.json` = `[]`), frontend
        same-origin donc fonctionnel ;
      - dérive d'images : dev compose `postgres:15` / `rabbitmq:3` / `opensearch:2` vs k8s
        `postgres:17` / `rabbitmq:3.13` / `opensearch:2.17.0` ;
      - `docker-compose.dev.yml` ne monte **pas** `init-db.sql` et n'a ni collector ni
        annotator.

      Vérifié : `dotnet test src/backend/` → 9 suites, **240 tests, 0 échec**
      (Market.Unit 54→57 avec les 3 nouveaux cas ; Market.Integration 32→31 car le template
      vide `UnitTest1.cs` laissé par `dotnet new` a été supprimé).
      `docker compose -f docker-compose.market.dev.yml config` → exit 0.
      **Aucun cluster k8s n'a été contacté** : tout ceci est lu dans les fichiers.

- [x] 🟠 **T8.8** **Les 4 décisions prises après T8.7** (utilisateur : « add them »).

      1. **8 flux RSS manquants en prod** ajoutés à `k8s/01-configmap.yaml` (index 40-47),
         champ par champ depuis `appsettings.Development.json`. Vérifié : 48 = 48, index
         contigus 0..47, **0 divergence de champ** (Type/Url/RateLimit/Name).
      2. **Clés providers market** dans `scripts/provision-k8s-secrets.sh` :
         `EODHD_API_KEY`, `TWELVEDATA_API_KEY`, `ALPHAVANTAGE_API_KEY`, `TIINGO_API_KEY`,
         `MARKETSTACK_API_KEY`, `FMP_API_KEY`. Vide autorisé mais **averti** à la fin, car
         une clé vide échoue en auth silencieusement (lacune 23). Boucle POSIX simple —
         pas de `declare -A`, inexistant sur le bash 3.2 de macOS. `k8s/SECRETS.md` à jour.
      3. **Versions d'images épinglées** sur celles que k8s et les stacks e2e utilisent déjà :
         dev compose `postgres:15`→`17`, `rabbitmq:3-management`→`3.13-management`,
         `opensearch:2`→`2.17.0`, `opensearch-dashboards:2`→`2.17.0`,
         `node:20-alpine`→`22-alpine` ; `Search.Integration.Tests` `postgres:15`→`17`
         (seule suite qui testait une base qu'aucun environnement ne fait tourner).
         Chaque tag vérifié existant via `docker manifest inspect` — cela prouve que le tag
         existe, **pas** qu'il est le plus récent en amont.
      4. **`docker-compose.dev.yml` réécrit.** Cassé bien au-delà des deux lacunes signalées :
         le contexte de build `search` était `./src` alors que `Search.Dockerfile` fait
         `COPY src/backend/...` → l'image ne pouvait pas se construire ; le frontend montait
         `./frontend/netjournal-app`, chemin inexistant. Les deux corrigés, `init-db.sql`
         monté, `collector` + `annotator` ajoutés. Le collector ne reçoit **aucun**
         `Collector__Sources__*` : appsettings reste la source unique — une troisième liste
         recopiée à la main est précisément la dérive qui avait laissé 8 flux en retard.

      Vérifié : `docker compose -f docker-compose.dev.yml build search` **réussit** ; le même
      build avec l'ancien contexte `./src` échoue sur
      `"/src/backend/NetJournal.Shared": not found`. `docker compose config` propre sur les
      deux stacks dev. `Search.Integration.Tests` sur `postgres:17` → 9 tests, 0 échec.
      La boucle de clés du script a été **extraite du script livré** et exécutée avec un
      stdin pipé : 6 clés lues dans l'ordre, vides suivis correctement.
      **La stack dev complète n'a pas été démarrée** — seule l'image search a été construite,
      donc le câblage collector/annotator est validé en configuration, pas observé à l'exécution.

- [x] 🟢 **T8.9** **Market fusionné dans les stacks NetJournal** (utilisateur 2026-12-20 :
      « market is not independent from net journal it is a part of it »).

      `docker-compose.market.dev.yml` **supprimé**. Ses trois services (`market-api`,
      `market-collect`, `market-articles`) sont repris tels quels dans `docker-compose.dev.yml`
      et dans `docker-compose.e2e.full.yml` ; les deux fichiers valident (`docker compose
      config`, 11 services chacun) et partagent désormais le postgres, le broker et le réseau
      du produit.

      **Rien n'a été perdu — vérifié, pas regardé** : extraction de chaque entrée d'environnement
      par service dans les deux fichiers puis diff → **31 entrées de chaque côté**, identiques
      sauf deux changements volontaires :
      1. `Market__Articles__PollingIntervalMinutes` : défaut `0` → `20`.
      2. un fragment de commentaire `(decision #10)` retiré.

      **Deux pièges rencontrés en les écrivant :**
      1. **Nom de volume déjà pris.** Baptisé d'abord `market_pgdata`, ce qui résout
         `netjournal_market_pgdata` — un volume **existant** (2026-12-16) contenant déjà un
         postgres initialisé. postgres n'exécute `/docker-entrypoint-initdb.d` **que sur un
         répertoire de données vide** : monter ce volume aurait silencieusement sauté `init-db.sql`
         *et* `seed-market.sql`, pour une base sans schéma ni seed. Renommé `e2e_pgdata`
         (nom vérifié libre), commentaire expliquant pourquoi dans le fichier.
      2. **`--abort-on-container-exit`.** Les deux stacks tournent avec ce drapeau ; un worker
         qui termine (défaut `0`) quitte en 0 et **abandonne toute la stack**. Les deux
         intervalles sont donc à défaut `20`, positif.

      Les mappages de ports hérités (5433 / 5673 / 15673) sont **supprimés volontairement** :
      ils n'existaient que pour ne pas entrer en collision avec la stack principale — les
      services market atteignent maintenant `postgres` et `rabbitmq` par leur nom interne.

      **Conservation assumée de `docker-compose.market.e2e.yml`** : ce n'est pas une stack
      d'exécution mais le gate déterministe (service `verify`, 12 assertions curl) piloté par
      `scripts/run-e2e-market.sh`. Le plier dans `e2e.full` imposerait de monter collector,
      annotator, OpenSearch et frontend pour douze assertions, et mettrait des appels providers
      live plus une dépendance LLM dans un gate qui doit passer à chaque run.

      **Révisé 2026-12-23** : cette conservation est annulée. Le fichier et son script
      piloteur sont supprimés ; le job `verify` vit dans `docker-compose.e2e.full.yml` sous
      `profiles: ["market"]`. Les deux objections ci-dessus ne survivent pas au déplacement :
      aucun appel provider ni LLM n'est ajouté (le service `verify` est inchangé au fond), et
      `run --rm verify` ne monte que `verify` + `market-api` → `postgres`/`rabbitmq`, pas
      collector/annotator/OpenSearch/frontend. Le seul vrai piège est `--abort-on-container-exit`
      (`verify` quitte dès ses assertions finies et aborte tous les conteneurs) — d'où le profile.

      **Non fait / non vérifié** : `k8s/` et `azure-pipelines.yml` ne mentionnent toujours pas
      Market (lacune 15 ouverte) ; **aucune de ces deux stacks fusionnées n'a été démarrée** —
      validation en configuration uniquement. Les cours market de 2026-12-18 vivent dans un
      autre volume (`netjournal-market_market_pgdata`), toujours sur le disque mais non
      référencé : un `down -v` + `up` repart de `seed-market.sql`, pas de cet historique.

- [ ] 🟢 **T8.10** **Readers `news` dans le Collector** (utilisateur 2026-12-20 : collecte
      d'articles pour la connaissance générale, pas seulement finance/ticker).

      `NewsReaderBuilder` dispatche sur `SourceConfig.Provider` vers **4 providers vérifiés en
      live** (marketaux, finnhub, guardian, newsdata) ; `NewsReader` porte un seul parse JSON
      dont les différences vivent dans un record `NewsShape` (chemins pointillés). Chaque nom de
      champ a été lu sur une **réponse live**, pas sur une page de doc.

      **Deux providers recherchés sont absents volontairement** : `alphavantage` (`NEWS_SENTIMENT`
      répond « this is a premium endpoint » sur une clé gratuite — rien à parser) et `gdelt`
      (limite ce réseau avant de rendre un article — noms de champs non observables, donc non
      devinés). Un provider non listé **lève**.

      Deux faits à retenir : **Guardian est le seul des six** à rendre du vrai texte d'article sur
      un palier gratuit (`fields.body`, 3–4k caractères ; les autres donnent un extrait), et le
      champ `content` gratuit de NewsData est la chaîne littérale `ONLY AVAILABLE IN PAID PLANS`,
      donc exclu des candidats corps pour ne jamais être stocké comme corps d'article.

      **Identifiants** : la ligne de config porte le **NOM** de la variable d'environnement,
      `IConfiguration` en résout la **valeur**. La clé est ajoutée à l'URL de **requête**
      uniquement, jamais à `SourceConfig.Url` — cette valeur est la clé `source_cache` en Postgres
      et est imprimée dans chaque ligne de log. `ConditionalFetcher` prend un `requestUrl`
      optionnel précisément pour cela ; les trois readers existants sont inchangés.

      **Testé** : `NewsReaderTests` 8 tests. Un premier run échouait en **62 s** — le test
      construisait son reader sans `httpClientFactory`, donc le builder fabriquait un `HttpClient`
      **réel** (`SourceHttp.Create`, timeout 30 s) et le test sortait vers le réseau, avec
      relance par le pipeline par défaut. Corrigé en injectant le factory : **62 s → 79 ms**.
      Suite backend complète relancée projet par projet : **310 tests, 0 échec**.

      **Fait depuis (2026-12-20, session suivante)** : 7 entrées `Collector:Sources` de type
      `news` ajoutées (marketaux ×2, finnhub, guardian ×2, newsdata ×2 — modes ticker *et*
      tout-sujet). Chaque URL a été sondée en live **avant** d'être écrite en config.

      Deux faits découverts en sondant, pas en supposant : **`section=` de Guardian ne prend
      qu'une valeur** (`section=business,economy` répond 200 avec **0 résultat**, `section=business`
      seul rend 20 — une liste à virgules est un vide silencieux, pas une erreur) ; et
      **`category=business` de NewsData sans `language=en` rend des ordures non anglaises**.
      `finnhub /company-news` est écarté : il exige `from`/`to` et le collector n'a **aucun
      templating de date**, donc une fenêtre codée figerait dessus. `/news?category=general`
      (sans date) sert à la place.

      **Le vrai obstacle n'était pas les readers.** Une première collecte a rendu
      `0 retrieved, 0 new` **sans aucun warning** : (1) `ASPNETCORE_ENVIRONMENT` ne fixe pas
      l'environnement d'un hôte générique Worker — c'est **`DOTNET_ENVIRONMENT`** — donc
      `appsettings.Development.json` (seul endroit où vivent `Collector:Sources`) n'était jamais lu
      et la liste était **vide** ; (2) deux dépendances captives rendaient le worker
      **introuvable en Development** (validation de scope activée) : `ICommandHandler<,>` puis
      `MassTransit.IPublishEndpoint`, tous deux **scoped**. Corrigé par `IDispatcher` +
      `IServiceScopeFactory`, la forme que `MarketCollectWorker` utilise déjà.

      **Première collecte réelle : `433 retrieved, 424 new`** — table 35 → **459 articles**, dont
      **89 `news`**. Les 7 URLs sont en `source_cache`, chacune **sans clé** (vérifié en base, pas
      seulement en test). Guardian Business : 20 articles, **avg 10 018 caractères**.
      `content like '%ONLY AVAILABLE IN PAID PLANS%'` → **0 ligne**. 32 sources RSS en 404
      (`economic-research.bnpparibas.com`) isolées comme prévu — alimentations mortes préexistantes.

      **Non fait** : la collecte n'a pas tourné **dans l'image Docker** (celle-ci a 3 jours et
      précède `NewsReader` ; `pull_policy: if_not_present` la réutilisera telle quelle —
      `docker compose build collector` est requis). `docker-compose.e2e.full.yml` ne fixe toujours
      que `ASPNETCORE_ENVIRONMENT` — son gate reste vert grâce à l'injection `Collector__Sources__*`
      par variables d'environnement, mais il collecterait rien si cette injection disparaissait.

## Phase 9 — Sync docs (SDD step 4)

- [ ] 🟢 **T9.1** Spec → statut `APPROVED — IMPLEMENTED` (date) ; plan → `EXECUTÉ` +
      résultat des suites.
- [x] 🟢 **T9.2** `SPEC.md` (racine — déplacé le 2026-12-16 depuis
      `docs/superpowers/specs/2026-12-15-system-reality-spec.md`, à côté de `CLAUDE.md`) :
      NetJournal.Market ajouté aux services (§2), contrats HTTP (§3.1), schéma (§3.3,
      7 tables `market_*`), clés de config (§3.4), comportement par run-mode (§4.5),
      lacunes (§5.1) et statut de vérification (§6). market-admin **non** ajouté aux
      services : il n'existe pas encore (phase 6).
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