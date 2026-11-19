# Collector source resilience + parallel per-source collection — implementation plan

Date: 2026-11-18 · Spec : [`2026-11-18-collector-source-resilience-design.md`](./2026-11-18-collector-source-resilience-design.md) (APPROVED, rev b)
· Status : **EXECUTÉ (2026-11-19)** — Phases 0–5, TDD strict. Suite vert: `dotnet test src/backend/` (46 collector + 82 autres unit/integration, exit 0).

Objectif : implémenter la spec approuvée — collection **polie, cheap, non-blockante et
parallèle** : conditional GET (`If-None-Match`/`If-Modified-Since`) avec cache ETag partagé
(Postgres `source_cache`), cooldown **persisté par source** sur 429 (jamais de `Task.Delay`
dans le cycle), fan-out **parallèle borné** (`Collector:MaxParallelSources`, défaut 2) où
chaque source = pipeline complet isolé (fetch → insert ses articles → publish ses new),
`User-Agent` honnête, jitter anti-bot sur le scraper, et les 8 flux vérifiés ajoutés au
config dev.

Règles projet (CLAUDE.md) : abstraction `NetJournal.Shared` pour tout externe ; `Npgsql`
confiné à l'infra Shared ; InMemory/fakes **uniquement dans les tests** ; xUnit + NSubstitute
+ FluentAssertions + Bogus ; packages au plus récent, jamais `Version="*"`.

## Décisions lockées (le design laissait ces points « au builder »)

1. **Seam helper partagé** : `ConditionalFetcher` — **classe concrète** (pas de base
   abstraite) injectée dans chaque reader. Elle porte HTTP+state (conditional GET, 304,
   429→cooldown, 5xx→retry, upserts, HttpClient per-instance + UA). Les 3 readers ne
   gardent que leur **parse** (XML / JSON / HTML). Constructeur testable :
   `ConditionalFetcher(HttpClient, ISourceCacheRepository, SourceConfig, ResiliencePipeline? = null, TimeSpan maxRetryAfter)`.
2. **Primitive parallèle** : `Parallel.ForEachAsync` + `MaxDegreeOfParallelism =
   command.MaxParallelSources` (pas `SemaphoreSlim` manuel) — isolation par itération
   propre, cancellation native, agrégation via compteurs `Interlocked`.
3. **Le cap parallèle voyage dans la commande** : `CollectArticlesCommand(int MaxArticles = 2000,
   int MaxParallelSources = 2)` ; le worker lit `Collector:MaxParallelSources` (défaut 2)
   et le transmet → handler unit-testable sans `IConfiguration`.
4. **Cap `Retry-After`** : **pas de nouvelle clé config** — dérivé de l'intervalle de
   polling existant (`PollingIntervalMinutes` > `PollingIntervalHours`, même précédence
   que le worker ; défaut 6 h). `Retry-After` **absent/incrustable** sur un 429 →
   **pas de cooldown persisté** ; le 429 est traité comme transitoire → la retry
   exponentielle Polly existante prend le relais (préserve le comportement du commit
   `6591b35`). Parseable mais **énorme** → cap = polling interval puis persisté.
5. **Headers conditionnels** : les deux (`If-None-Match` + `If-Modified-Since`) quand le
   cache en a les deux (RFC 7232) ; `If-None-Match` seul quand seule l'ETag est connue.
6. **Jitter** : hardcodé `Uniform(2..5 s)` dans `Scraper` avant le GET (spec : « low value,
   kept light »), extrait en méthode `internal static` testable via l'`InternalsVisibleTo`
   existant.
7. **Sémantique `MaxArticlesPerCycle`** : **cap par source** (le worker transmet tel quel ;
   le handler ne décrémente plus) ; le total cross-source n'est **plus** borné à 2000.
   Changement de sémantique signalé dans le commit + commentaire config.
8. **Garde de taille 5 Mo** : remontée dans `ConditionalFetcher` (partagée par les 3
   readers — aujourd'hui seule l'RSS l'avait) ; au-delà → `InvalidDataException`
   (non retryable, sémantique inchangée).

**Commandes de validation** :

- Unit (tous services) : `dotnet test src/backend/` — si Docker indispo, restreindre :
  `dotnet test src/backend/ --filter FullyQualifiedName!~Integration`
- Shared intégration (Postgres Testcontainers, Docker requis) :
  `dotnet test src/backend/NetJournal.Shared.Integration.Tests`
- Smoke dev : `docker compose -f docker-compose.dev.yml up` (**après** récréation du
  volume `pgdata` — voir Phase 1 T1.4).

**Légende** : ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

---

## Phase 0 — Cadrage & garde-fous (≈ 15 min)

- [ ] **T0.1** `git status` propre ; committer la spec (aujourd'hui untracked) puis ce plan :
      `docs: approve collector source-resilience design + implementation plan`.
- [x] **T0.2** Relecture spec + décisions fixes lockées ci-dessus (rev a + b : cooldown
      persisté **sans** cap fixe, **sans** `Task.Delay` dans le cycle ; collection
      **parallèle** cap 2 ; indépendance jusqu'au DB+publish (choix (b)) ; `source_cache`
      idempotent `ON CONFLICT DO UPDATE` ; `HttpClient` per-instance ; UA honnête ;
      `init-db.sql` + **pas** de `EnsureSchemaAsync`).
- [ ] **T0.3** Baseline verte : `dotnet test src/backend/` (Docker actif pour les
      intégrations ; sinon le filtre `!~Integration`).
- [ ] **T0.4** Vérifier que Docker est dispo pour la Phase 1 (Testcontainers Postgres).

---

## Phase 1 — Shared : `source_cache` (TDD, intégration)

Fichiers :

| Rôle | Fichier |
|---|---|
| DDL | `docker/init-db.sql` (ajout en fin de fichier) |
| Value object (nouveau) | `src/backend/NetJournal.Shared/Domain/ValueObjects/SourceCacheEntry.cs` |
| Interface (nouvelle) | `src/backend/NetJournal.Shared/Infrastructure/Repositories/ISourceCacheRepository.cs` |
| Implémentation (nouvelle) | `src/backend/NetJournal.Shared/Infrastructure/Repositories/PostgresSourceCache.cs` |
| Tests intégration (nouveaux) | `src/backend/NetJournal.Shared.Integration.Tests/PostgresSourceCacheTests.cs` |

### T1.1 🔴 Tests intégration d'abord (pattern `PostgresRepositoryTests.cs`)

Nouveau `PostgresSourceCacheTests : IAsyncLifetime` — `PostgreSqlContainer("postgres:17")`
+ `CREATE TABLE IF NOT EXISTS source_cache (...)` **identique** à la DDL de T1.3.

- [ ] `GetAsync` sur table vide → `null`.
- [ ] `UpsertAsync(entry)` puis `GetAsync` → roundtrip `ETag`, `LastModified`,
      `NextAttemptAtUtc` (y compris `null`).
- [ ] Upsert 2× de la même ligne avec valeurs différentes → mise à jour (pas d'erreur,
      dernière valeur lisible) — idempotence `ON CONFLICT DO UPDATE`.
- [ ] 10 upserts **concurrents** de la même ligne (`Task.WhenAll`) → aucun throw.

### T1.2 🟢 Abstraction + implémentation

- [ ] `SourceCacheEntry.cs` :
      `public record SourceCacheEntry(string SourceUrl, string? ETag, DateTime? LastModified, DateTime? NextAttemptAtUtc);`
- [ ] `ISourceCacheRepository.cs` : `Task<SourceCacheEntry?> GetAsync(string sourceUrl, CancellationToken ct)`
      + `Task UpsertAsync(SourceCacheEntry entry, CancellationToken ct)`.
- [ ] `PostgresSourceCache.cs` : `sealed class PostgresSourceCache(string connectionString) : ISourceCacheRepository`
      (Dapper + `Npgsql`, même style que `PostgresArticleRepository`) :
      - Get : `SELECT etag, last_modified, next_attempt_at FROM source_cache WHERE source_url = @SourceUrl`
        → `null` si aucune ligne.
      - Upsert : `INSERT INTO source_cache (source_url, etag, last_modified, next_attempt_at)
        VALUES (...) ON CONFLICT (source_url) DO UPDATE SET etag = EXCLUDED.etag,
        last_modified = EXCLUDED.last_modified, next_attempt_at = EXCLUDED.next_attempt_at,
        updated_at = now()` — **idempotent** (N tâches + réplicas en parallèle, rev b §3).
- [ ] **Pas** de registration DI ici (ça vient en Phase 2 T2.5 avec le wiring readers).

### T1.3 🟢 DDL `docker/init-db.sql`

- [ ] Apprendre en fin de fichier (miroir du bloc `articles`) :
      ```sql
      CREATE TABLE IF NOT EXISTS source_cache (
          source_url     TEXT        PRIMARY KEY,
          etag           TEXT,
          last_modified  TIMESTAMPTZ,
          next_attempt_at TIMESTAMPTZ,
          updated_at     TIMESTAMPTZ NOT NULL DEFAULT now()
      );
      ```
- [ ] **Note dev** (à répéter dans le commit) : un volume `pgdata` persistant ne
      **re-exécute pas** `init-db.sql` → recréer le volume en dev pour matérialiser
      `source_cache` (pas de `EnsureSchemaAsync` au startup — décision spec).

### T1.4 🧪 Validation

- [ ] `dotnet test src/backend/NetJournal.Shared.Integration.Tests` → vert (Docker).
- [ ] `dotnet test src/backend/` → vert global.

**Checkpoint 1** : commit `feat(shared): source_cache repository (etag/last-modified/cooldown)`.

---

## Phase 2 — Collector : `ConditionalFetcher` + readers + DI

Fichiers :

| Rôle | Fichier |
|---|---|
| Seam HTTP+state (nouveau) | `src/backend/NetJournal.Collector/Infrastructure/Sources/ConditionalFetcher.cs` |
| Exception retryable (nouvelle) | `src/backend/NetJournal.Collector/Infrastructure/Sources/RetryableHttpException.cs` |
| Factory HttpClient (nouvelle) | `src/backend/NetJournal.Collector/Infrastructure/Sources/SourceHttp.cs` |
| Readers (modifiés) | `Infrastructure/Sources/RssReader.cs`, `ApiReader.cs`, `Scraper.cs` |
| Builders (modifiés) | `Infrastructure/Sources/RssReaderBuilder.cs`, `ApiReaderBuilder.cs`, `ScraperReaderBuilder.cs` |
| Pipeline (modifié) | `Infrastructure/RateLimiting/RateLimiterFactory.cs` |
| DI (modifié) | `src/backend/NetJournal.Collector/Program.cs` |
| Tests (nouveaux) | `src/backend/NetJournal.Collector.Unit.Tests/Sources/ConditionalFetcherTests.cs`, `Sources/RssReaderTests.cs`, `Sources/ApiReaderTests.cs`, `Sources/ScraperTests.cs`, `Sources/SourceHttpTests.cs`, `Infrastructure/FakeHttpHandler.cs` |
| Tests (modifiés) | `RateLimiterFactoryTests.cs` |

### T2.1 🔴 `ConditionalFetcherTests` (rouge) — faux handler injecté

`FakeHttpHandler` (tests-only ; précédent : Annotator `HtmlArticleBodyFetcher` + `HttpClient`)
: enfile des `HttpResponseMessage` prédéfinis et **capture** les requêtes envoyées
(headers, validators). `ISourceCacheRepository` en NSubstitute. Pipeline de test court
(`MaxRetryAttempts = 1`, `Delay = 10ms`) passé via le constructeur pour ne pas attendre
l'exponentielle réelle.

- [ ] **200 + ETag/Last-Modified** → `Content` (bytes) ; `UpsertAsync` appelé avec
      `ETag`/`LastModified` nouveaux + `NextAttemptAtUtc = null` (**cooldown effacé**).
- [ ] **200 + upsert qui throw** → `Content` quand même (best-effort : swallow + log) —
      les articles fraîchement parsés ne sont jamais perdus.
- [ ] **304** → `Unchanged` ; `UpsertAsync` **jamais** appelé ; requête capturée porte
      `If-None-Match` (si entry.ETag) / `If-Modified-Since` (si entry.LastModified) /
      les deux si les deux.
- [ ] **429 + `Retry-After: 120`** → `CooldownSet` ; upsert stocke
      `NextAttemptAtUtc ≈ now + 120s` (ETag/LM antérieures **préservées**) ;
      **durée du `FetchAsync` < 2 s** (aucun `Task.Delay` dans le chemin — rev a §1).
- [ ] **429 + `Retry-After` absent/garbage** → throw `RetryableHttpException`
      (retry exponentielle Polly = fallback, décision 4) ; **pas** d'upsert cooldown.
- [ ] **429 + `Retry-After` énorme** (999999 s, `maxRetryAfter = 10 min`) →
      `NextAttemptAtUtc ≈ now + 10 min` (cap = polling interval, décision 4).
- [ ] **503** → `RetryableHttpException` après épuisement des retries
      (**garde de régression** contre le switch `GetByteArrayAsync`→`SendAsync`).
- [ ] **404** → exception **non** retryable ; **1 seul** essai HTTP
      (conséquence assumée du `SendAsync` : plus de 5 retries sur une 404 — gain).
- [ ] **cooldown actif** (entry.`NextAttemptAtUtc` dans le futur) → `CooldownActive` ;
      **zéro** requête HTTP ; **zéro** upsert.
- [ ] **`cache.GetAsync` qui throw** (blip DB) → on avance **sans** validators
      (pas de headers If-*) ; 200 → `Content` (dégradation = re-download, jamais un échec).
- [ ] **Content > 5 Mo** → `InvalidDataException` (garde partagée, décision 8).

### T2.2 🟢 `ConditionalFetcher`

- [ ] `enum FetchResultKind { Content, Unchanged, CooldownActive, CooldownSet }` +
      `record FetchResult(FetchResultKind Kind, byte[]? Content)` (même fichier).
- [ ] `RetryableHttpException : Exception` (distinct de `HttpRequestException` — celle-ci
      ne couvre plus que les **fautes transport** avec `SendAsync`).
- [ ] `FetchAsync(CancellationToken ct)` :
      1. `entry = cache.GetAsync(config.Url, ct)` — **échec non fatal** (log + entry null).
      2. `entry?.NextAttemptAtUtc > UtcNow` → log « cooldown until {T} » → `CooldownActive`.
      3. `HttpRequestMessage` GET ; headers conditionnels (décision 5).
      4. `resp = await _pipeline.ExecuteAsync(t => _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, t), ct)` :
         - `304` → `Unchanged` (pas d'upsert).
         - `429` → parse `Retry-After` (delta-seconds **ou** HTTP-date) → cap (décision 4)
           → upsert best-effort (conserver validators existants) → `CooldownSet` ;
           non parseable → `throw new RetryableHttpException(...)`.
         - `>= 500` → `throw new RetryableHttpException(...)`.
         - `400..499` (≠429) → `throw new HttpStatusException(...)` **non** retryable.
         - `2xx` → guard 5 Mo → `ReadAsByteArrayAsync` → upsert best-effort
           (new validators + `NextAttemptAtUtc = null`) → `Content`.
- [ ] Constructeur : `(HttpClient http, ISourceCacheRepository cache, SourceConfig config,
      ResiliencePipeline? pipeline = null, TimeSpan maxRetryAfter = default(6h))` —
      `pipeline ?? RateLimiterFactory.Create(config)`.

### T2.3 🔴🟢 Pipeline (`RateLimiterFactory`)

- [ ] `RateLimiterFactoryTests` : adapter — le `HttpRequestException` simulé reste
      retryable (**faute transport**) ; **ajouter** : `RetryableHttpException` retryé
      (5xx) ; `InvalidDataException` **non** retryé (inchangé).
- [ ] `RateLimiterFactory.Create` : `ShouldHandle = new PredicateBuilder()
      .Handle<HttpRequestException>().Handle<RetryableHttpException>()` (timeout 30 s +
      `ConcurrencyLimiter` inchangés).

### T2.4 🔴🟢 Readers + builders + UA

- [ ] 🔴 `RssReaderTests` / `ApiReaderTests` / `ScraperTests` (rouge) :
      - 200 (fixture XML / JSON / HTML) → articles parsés, `Take(maxItems)` respecté.
      - `Unchanged` / `CooldownSet` (fetcher stub NSubstitute-like ou `FakeHttpHandler`) → `[]`.
      - `SourceHttpTests` / test builder : l'`User-Agent` du **config** est injecté dans
        la requête réelle (factory de handler capturant).
- [ ] 🟢 `SourceHttp.cs` : `public static HttpClient Create(string userAgent)` →
      per-instance, `Timeout = 30s`, header `User-Agent` (remplace les 3 `static
      s_httpClient` + littéraux `NetJournal-Collector/1.0`).
- [ ] 🟢 Readers : `static s_httpClient` supprimés ; constructeur `+ ConditionalFetcher`
      ; `FetchAsync` : `var r = await _fetcher.FetchAsync(ct)` ; `Kind != Content` → `[]` ;
      sinon parse de `r.Content` (RSS : `XmlReader` sur `MemoryStream`, garde 5 Mo
      **supprimée du reader** — elle vit dans le fetcher ; API/Scraper :
      `Encoding.UTF8.GetString`). `ISourceReader` : **inchangé**.
- [ ] 🟢 `Scraper` : `await Task.Delay(Scraper.ResolveJitter(), ct)` avant le fetch
      (`internal static TimeSpan ResolveJitter() => TimeSpan.FromSeconds(Uniform(2..5))` —
      testable via l'`InternalsVisibleTo` existant ; un test unit borne la plage, sans
      attendre 2 s).
- [ ] 🟢 Builders : `public XReaderBuilder(IConfiguration config, ISourceCacheRepository cache,
      Func<SourceConfig, HttpClient>? httpClientFactory = null)` — `Build()` :
      `userAgent = config.GetValue("Collector:UserAgent", "NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)")` ;
      `maxRetryAfter` = polling interval (même lecture minutes>hours que le worker) ;
      `http = httpClientFactory?.Invoke(cfg) ?? SourceHttp.Create(userAgent)` ;
      `new ConditionalFetcher(http, cache, cfg, maxRetryAfter: ...)` ;
      `new XReader(cfg.Url, cfg.Name, cfg, fetcher)`. L'interface `ISourceReaderBuilder`
      reste `Build(SourceConfig)`.

### T2.5 🟢 DI `Program.cs`

- [ ] `builder.Services.AddSingleton<ISourceCacheRepository, PostgresSourceCache>(_ =>
      new PostgresSourceCache(postgresConnStr))` (à côté de `IArticleRepository`).
- [ ] Builders : DI résout `IConfiguration` + `ISourceCacheRepository` (singletons).
- [ ] ⚠️ Cohérence de checkpoint : après ce commit, l'app démarre (tous les deps du
      wiring readers sont enregistrés).

### T2.6 🧪 Validation

- [ ] `dotnet test src/backend/` → vert (unit ; Docker si dispo).
- [ ] Smoke compilation/app : `dotnet run --project src/backend/NetJournal.Collector`
      démarre sans erreur DI (killable après le log de démarrage).

**Checkpoint 2** : commit `feat(collector): conditional GET + per-source cooldown (shared fetcher, honest UA)`.

---

## Phase 3 — Handler : pipeline parallèle par source (TDD)

Fichiers :

| Rôle | Fichier |
|---|---|
| Handler (modifié) | `src/backend/NetJournal.Collector/Application/Handlers/CollectArticlesHandler.cs` |
| Command (modifiée) | `src/backend/NetJournal.Collector/Application/Commands/CollectArticlesCommand.cs` |
| Worker (modifié) | `src/backend/NetJournal.Collector/Worker/CollectWorker.cs` |
| Tests (réécrits) | `src/backend/NetJournal.Collector.Unit.Tests/CollectArticlesHandlerTests.cs` |
| Tests (étendus) | `src/backend/NetJournal.Collector.Unit.Tests/Worker/CollectWorkerTests.cs` |

### T3.1 🔴 `CollectArticlesHandlerTests` (rouge — réécriture)

- [ ] **Pipeline par source** : 2 readers, articles distincts → `InsertUniqueAsync` appelé
      **1× par source** (batch = les articles de CE source) ; `publish` appelé pour chaque
      new ; `CollectResult.Retrieved` = somme fetch, `New` = somme insérés.
- [ ] **Cap par source** (décision 7) : `MaxArticles = 10`, 2 readers → **chacun** reçu
      `FetchAsync(10, ...)` (plus de décrément `remaining`) ; un reader qui renvoie 100
      articles → les 100 sont insérés (plus de total global borné).
      → **supprimer/adapter** les vieux `HandleAsync_ShouldStopWhenMaxReached` et
      `HandleAsync_ShouldRespectMaxArticlesAcrossReaders` (sémantique séquentielle morte)
      + l'attente « repo consulté avec batch vide ».
- [ ] **Batch vide → pas d'appel repo** : reader → `[]` (304/429) →
      `InsertUniqueAsync` **non** appelé pour cette source.
- [ ] **Isolation** : 1 reader qui throw (non `OperationCanceled`) → les autres
      fetch→insert→publish normalement ; résultat = somme des sains.
- [ ] **Cap global respecté** : `MaxParallelSources = 2`, 5 readers dont `FetchAsync`
      incrémente un compteur `Interlocked` + `Task.Delay(50ms)` → max concurrent observé
      **≤ 2** ; `MaxParallelSources = 1` → max = 1 (séquentiel).
- [ ] **Cancellation** : `ct` annulé → `HandleAsync` throw `OperationCanceledException`
      (jamais avalé).
- [ ] **Agrégation thread-safe** : 10 readers × 3 articles → `Retrieved = 30`
      (smoke `Interlocked`/`ConcurrentBag`).

### T3.2 🟢 Handler

- [ ] `CollectArticlesCommand(int MaxArticles = 2000, int MaxParallelSources = 2)`
      (`CollectResult` inchangé).
- [ ] `HandleAsync` :
      ```csharp
      int retrieved = 0, fresh = 0;
      await Parallel.ForEachAsync(readers,
          new ParallelOptions { MaxDegreeOfParallelism = command.MaxParallelSources, CancellationToken = ct },
          async (reader, ct) =>
          {
              try
              {
                  var articles = (await reader.FetchAsync(command.MaxArticles, ct)).ToList();
                  Interlocked.Add(ref retrieved, articles.Count);
                  if (articles.Count == 0) return;
                  var newArticles = (await repo.InsertUniqueAsync(articles, ct)).ToList();
                  Interlocked.Add(ref fresh, newArticles.Count);
                  foreach (var a in newArticles)
                      await publishEndpoint.Publish(new ArticleCollected(a.Id), ct);
              }
              catch (Exception ex) when (ex is not OperationCanceledException)
              {
                  logger.LogWarning(ex, "Source '{SourceType}' failed this cycle; isolated", reader.SourceType);
              }
          });
      return new CollectResult(Volatile.Read(ref retrieved), Volatile.Read(ref fresh));
      ```
      (chacque source = pipeline complet isolé : fetch → insert → publish → la
      `source_cache` a déjà été upsertée **dans** `FetchAsync`.)

### T3.3 🔴🟢 Worker

- [ ] 🔴 Test : worker (`IConfiguration` in-memory `MaxArticlesPerCycle = 3000`,
      `MaxParallelSources = 2`, `IBusReadyGate.IsReady = true`, handler + bus NSubstitute)
      → premier `HandleAsync` reçoit `CollectArticlesCommand(MaxArticles: 3000, MaxParallelSources: 2)`
      (capturé via `Arg.Do`, puis token lié annulé → arrêt propre).
- [ ] 🟢 Worker : `var maxParallel = config.GetValue<int>("Collector:MaxParallelSources", 2);`
      → `new CollectArticlesCommand(maxArticles, maxParallel)` ; log mis à jour
      (`MaxArticlesPerCycle: {Max} (per-source cap), MaxParallel: {P}`).
- [ ] `ResolveInterval` + `CollectWorkerTests` existants : **inchangés** (polling intact).

### T3.4 🧪 Validation

- [ ] `dotnet test src/backend/` → vert.

**Checkpoint 3** : commit `feat(collector): parallel per-source pipeline under global cap (MaxArticlesPerCycle → per-source)`.

---

## Phase 4 — Config + sources

Fichiers : `src/backend/NetJournal.Collector/appsettings.json`,
`src/backend/NetJournal.Collector/appsettings.Development.json`.

- [ ] **T4.1** `appsettings.json` (`Collector:`) : ajouter
      `"MaxParallelSources": 2` et
      `"UserAgent": "NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)"`
      (+ commentaire JSON `//` non supporté → porter la sémantique per-source dans le
      commit/README, pas dans le JSON).
- [ ] **T4.2** `appsettings.Development.json` (`Collector:Sources`, fin du tableau —
      40 sources actuelles) : ajouter les 8 flux **vérifiés `200` le 2026-11-18** (spec) :

      | Name | Type | Url | RateLimit |
      |---|---|---|---|
      | Le Monde Économie | rss | `https://www.lemonde.fr/economie/rss_full.xml` | 5 |
      | BFM Business Économie | rss | `https://www.bfmtv.com/rss/economie/` | 5 |
      | France Info Économie | rss | `https://www.francetvinfo.fr/economie.rss` | 5 |
      | France Info À la une | rss | `https://www.francetvinfo.fr/titres.rss` | 5 |
      | CNBC Finance | rss | `https://search.cnbc.com/rs/search/combinedcms/view.xml?partnerId=wrss01&id=10000664` | 5 |
      | Yahoo Finance (AAPL) | rss | `https://feeds.finance.yahoo.com/rss/2.0/headline?s=AAPL&region=US&lang=en-US` | 5 |
      | FT Home | rss | `https://www.ft.com/rss/home` | 5 |
      | Investing.com FR | rss | `https://fr.investing.com/rss/news.rss` | 5 |

      (Exclus par la spec : Les Échos `403`, GDELT indéterminé, Alpha Vantage / Finnhub =
      clé requise. Ré-vérifier un `curl -I` rapide de chaque URL avant de commit, au cas
      où un feed aurait bougé depuis la vérification.)

- [ ] **T4.3** Note dev dans le commit : recréer le volume `pgdata` en dev
      (`docker compose -f docker-compose.dev.yml down -v` puis `up`) pour que
      `init-db.sql` crée `source_cache`.

**Checkpoint 4** : commit `chore(collector): config (MaxParallelSources, UserAgent) + 8 verified feeds`.

---

## Phase 5 — Recette finale & clôture

- [ ] **T5.1** Régression globale :
  - `dotnet test src/backend/` (unit tous services)
  - `dotnet test src/backend/NetJournal.Shared.Integration.Tests` (Docker)
  - (si Docker dispo) `dotnet test src/backend/` complet y compris Annotator/Search intégration.
- [ ] **T5.2** Smoke dev (Docker) : recréer `pgdata` → `docker compose -f
      docker-compose.dev.yml up` → **2 cycles** de polling (court-circuiter l'intervalle
      via env `COLLECTOR__POLLINGINTERVALMINUTES=2` si besoin) et vérifier aux logs :
      `source_cache` créée ; 2ᵉ cycle → `304` sur les flux inchangés (zéro re-download) ;
      UA honnête ; cycle non bloqué par un 429 ; ~40 petites transactions (cap 2).
- [ ] **T5.3** Checklist conformité (CLAUDE.md + spec) :
  - [ ] `grep -rn "static" src/backend/NetJournal.Collector/Infrastructure/Sources/*.cs`
        → plus de `static HttpClient` (per-instance partout).
  - [ ] `grep -rln "using Npgsql" src/backend/NetJournal.Shared/` → exactement
        `PostgresArticleRepository.cs` + `PostgresSourceCache.cs`.
  - [ ] Aucun `HtmlAgilityPack`/`System.ServiceModel.Syndication` hors readers ;
        aucun `Polly` hors collector ; `source_cache` n'existe que dans Shared+collector.
  - [ ] Fakes/InMemory **uniquement** dans `*.Tests` ; aucun `Version="*"` dans les csproj.
  - [ ] Isolation : un 429 / une panne DB **d'une** source n'interrompt ni ne retarde
        le cycle ni les autres sources (tests T3.1 + T2.1 le couvrent).
- [ ] **T5.4** MàJ statut spec :
      `2026-11-18-collector-source-resilience-design.md` →
      `Status: APPROVED — IMPLEMENTED (plan: 2026-11-18-collector-source-resilience-plan.md)` ;
      statut de ce plan → `EXECUTÉ (date)`.
- [ ] **T5.5** `git status` propre ; commits granulaires par phase ; **pas de push** sans
      demande explicite.

---

## Risques & points de vigilance

| # | Risque | Mitigation |
|---|---|---|
| 1 | **Changement de sémantique `SendAsync`** : `GetByteArrayAsync`/`GetStringAsync` throwaient sur tout non-2xx ; `SendAsync` ne throw que les fautes transport → 404 non retryé (gain), mais 5xx ne serait plus retryé sans la nouvelle exception typée | Garde de régression T2.1 (503 → `RetryableHttpException` retryé) + `Handle<RetryableHttpException>` dans le pipeline (T2.3). |
| 2 | **`source_cache` absente** sur un volume `pgdata` existant (init-db non re-joué) | `cache.GetAsync` **non fatal** (T2.1 : entry null + log) → dégradation = comportement d'aujourd'hui (re-download), jamais échec total ; note volume à recréer (T1.3/T4.3). |
| 3 | 40 `HttpClient` per-instance → 40 pools sockets | Coût négligeable ; c'est la décision rev b §4 (isolation vraie). Pool Npgsql ≥ 4 connexions conc. max (cap 2 : 2 inserts + upserts) ≪ défaut 100. |
| 4 | `IPublishEndpoint` partagé entre tâches parallèles | `PublishEndpoint` MassTransit est thread-safe ; smoke T3.1 (10 readers publish en parallèle) + e2e existante. |
| 5 | Interprétation « exponential fallback » du design (429 sans `Retry-After`) | Locké en décision 4 : = retry exponentielle Polly existante (comportement `6591b35` préservé) ; test dédié T2.1. |
| 6 | `MaxArticlesPerCycle` → per-source : le **total** d'un cycle peut dépasser 2000 | Décision assumée (rev b §5 : les flux réels renvoient < 100) ; documentée commit T3 + config. L'e2e full (`COLLECTOR__MAXARTICLES...=8`, 1 source) n'est pas affectée. |
| 7 | Jitter 2–5 s × N scrapers en parallèle | Cap 2 → ≤ 2 fetchs simultanés ; le jitter n'ajoute que du délai **avant** le GET, pas dans le pipeline d'insert/publish. |
| 8 | Timing flaky dans les tests (cooldown « < 2 s », jitter) | Tests temporels bornés large (assert `< 2 s` sur un chemin censé être ~0 s) ; jitter testé via `ResolveJitter()` (plage), jamais en mesurant le `FetchAsync`. |

## Hors périmètre (rappel non-goals spec)

- Pas de source-list en DB (la liste statique `Collector:Sources` reste dans `appsettings`).
- Pas de leader election / déduplication de polling (backoff + téléchargement partagés,
  pas le poll).
- Pas de sources à clé API (Alpha Vantage / Finnhub), pas de Les Échos / GDELT.
- Pas d'enum `last_status` général (extension future) ; pas de `EnsureSchemaAsync` au
  startup ; pas de nouveau package NuGet ; pas de changement Annotator / Search / frontend.
