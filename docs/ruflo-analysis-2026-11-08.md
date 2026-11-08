# NetJournal — Analyse Ruflo (2026-11-08)

> Mission `msn_a8a2b159ec66827491ddc62f`. Fait uniquement sur preuves exécutées
> cette session (build + `dotnet test`). Les items non vérifiés sont marqués
> **[à vérifier]** — jamais affirmés comme faits (règle d'intégrité de `claude.md`).

## ⚠️ CORRECTION (exécuté réellement, session 2026-11-08)

Le verdict « déjà protégé / pas de code » (ancien §3, §4 P0-a) était **FAUX**.
Écrit avant exécution réelle ; corrigé ici avec preuves. **Deux bugs de code**
étaient cachés par l'échec de port, non un simple conflit d'environnement :

1. **Swap d'arguments `WithPortBinding`** `IndexerIntegrationTests.cs:56`
   était `.WithPortBinding(9200, osHostPort)` — signature Testcontainers =
   `(external, internal)` → le host était **pinné à 9200** quelle que soit l'env
   var, donc l'override `TEST_OPENSEARCH_HOST_PORT` était **morte** (et le port
   interne était mal posé). Corrigé → `.WithPortBinding(osHostPort, 9200)`.
2. **Mauvais endpoint du handler** — le test construisait
   `new SearchRepository(options)` **sans URL** → le handler cherchait le
   OpenSearch **dev** (`localhost:9200`) pendant que le doc était indexé dans
   Testcontainers (`:9211`) → **0 hits**. Corrigé : l'URL du conteneur
   (`_osUrl`) est maintenant passée au `SearchRepository`.

**Suite complète verte après correction** :
`TEST_OPENSEARCH_HOST_PORT=9211 dotnet test src/backend/NetJournal.sln`
→ **0 échec / 37 tests** (7 suites ; cf. §3 tableau révisé).
`Search.Integration.Tests` passe en **1/1**. L'override d'env est maintenant
**fonctionnel** (plus nécessaire en CI où 9200 est libre, utile en local).

## 0. Task 0 — Fixture export/replay (DONE — replay verified; live re-export PENDING classifier)

`PendingArticlesAnnotationTests.cs` implémente déjà le pattern demandé et est
**vériifié** sur l'arbre de travail courant :

- **Export (opt-in)** `ExportPendingArticles_ShouldWrite_JsonFixtureFromLiveDb`
  : tire les lignes `status='pending_annotation'` via
  `IArticleQuery.GetByStatusAsync` (pas de Dapper/Npgsql brut — règle du projet)
  → écrit `fixtures/pending-articles.json`. Gate `NETJOURNAL_EXPORT_FIXTURE=1`.
- **Replay** `Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle`
  : charge le JSON **sans DB**, fait passer chaque article au **vrai**
  `LlmClient`. Échoue seulement si **tout** la metadata est vide (le mode
  « catch-all avale tout » masqué par un `catch` silencieux).
- DB **n'est plus nécessaire** pour les tests d'annotation. Confirmed.
- Fichiers : `…/PendingArticlesAnnotationTests.cs`, `…/fixtures/pending-articles.json`
  (seed 3 articles), `…/fixtures/README.md`, `IArticleQuery.GetByStatusAsync`.

**Preuves** : `dotnet build src/backend/NetJournal.sln` → 0 erreur ;
`dotnet test` → `Annotator.Integration` **6 passés / 48 s** (replay contre LLM
réel LM Studio `:1234`).
**Limite honnête** : l'export live DB→JSON **n'a pas** été relancé cette session
(aucun Postgres sur `:5432`) ; le seed commité est hand-curé. Relancer l'export
demande un Postgres levé.

## 1. Architecture actuelle

- **.NET 10 / C# 14**, microservices, **Clean Architecture**, **sans MediatR**
  → CQRS maison via `Dispatcher` + `IPipelineBehavior` (`LoggingBehavior`,
  `ValidationBehavior`) dans `NetJournal.Shared/DependencyInjection.cs`
  (`AddCQRS`).
- **Messaging** : MassTransit sur RabbitMQ (exchange `topic:netjournal.events`,
  keys `collector.ready` / `annotator.done`). `AnnotateConsumer` + `IndexerConsumer`
  sont `IConsumer<T>`.
- **Abstractions** (règle anti-fuite) :
  - DB → `IArticleRepository` / `IArticleQuery` / `IArticleCommand`
    (`PostgresArticleRepository`, Dapper/Npgsql **confiné** au wrapper).
  - Recherche → `ISearchRepository` (`SearchRepository`, OpenSearch **confiné**).
  - LLM → `ILlmClient` (`LlmClient` implémentation), endpoint compatible OpenAI
    (`Llm:Endpoint`, ex. LM Studio `:1234` / `gpt-oss-20b`).
- **Services** (arborescence réelle) :
  - `NetJournal.Collector` — collecte RSS/API/scraping → Postgres → publie
    `collector.ready` (gate `IBusReadyGate`).
  - `NetJournal.Annotator` — consomme `collector.ready` → LLM → `status=annotated`
    → publie `annotator.done`.
  - `NetJournal.Search` — API REST recherche **contient aussi** `IndexerConsumer`
    (indexation OpenSearch consomme `annotator.done`).
  - `NetJournal.Shared` — abstractions, Dispatcher, entités, exceptions.
- **Frontend** : Angular 21 + Material, Cypress e2e.
- **Orchestration** : Kubernetes (CronJob collecteur, workers RabbitMQ),
  Docker/Azure DevOps CI.

**Refactor récent (working tree, non encore commité)** :
- `ILlmClient` déplacé `Infrastructure/LLM/` → `Application/`
  (abstraction remonte — correct en clean arch ; l'impl reste en Infrastructure).
- `AnnotatorPostgresRepository` **supprimé** → l'Annotator réutilise
  `PostgresArticleRepository` / `IArticleQuery` de Shared (ce qui **autorise**
  l'export de fixture d'art 0).
- K8s : `02-secrets.yaml` + `13-ollama.yaml` supprimés → `SECRETS.md`
  + policies opensearch/data-services ajoutés (sécurisation).

## 2. Problèmes techniques (par priorité)

- **P0 — Faille « catch-all avale tout » dans `AnnotateHandler`**
  (`NetJournal.Annotator/Application/AnnotateHandler.cs:26-34`) : toute erreur LLM
  (endpoint down/timeout) → `EntityMetadata.Empty` en silence + `Console.WriteLine`.
  LLM tombé en dur ⇒ toute la pipeline produit de la metadata vide **sans alerte**.
  Le test de fixture garde le niveau unit, mais la production n'émet pas de signal
  (pas de compteur/métrique/health). **À corriger** : émettre un compteur/health
  au lieu de swallow silencieux.
- **P0 — Test d'intégration qui échoue** (voir §3) : conflit de port 9200.
- **P1 — Logging incohérent** : `AnnotateHandler` écrit en `Console.WriteLine`
  alors que Serilog est configuré (`Program.cs`) → logs hors pipeline structuré.
  Unifier sur Serilog (`ILogger`/`Log`).
- **P1 — Dérive doc/code** : `NETJOURNAL_TECH_GUIDE.md` liste un service
  `NetJournal.Indexer` distinct (en réalité `IndexerConsumer` dans `Search`) et
  mentionne **Ollama** (désormais endpoint compatible OpenAI / LM Studio ;
  `k8s/13-ollama.yaml` supprimé). À resynchroniser (§6).
- **P2 — Hygiène dépôt** : `Library/` untracked **et non gitignored**
  (`git check-ignore Library` → non ignoré) ; caches `.nuget/` à l'intérieur des
  projets de test (un est ignoré, **à vérifier** les autres). `Library/Application
  Support` ressemble à du cru local — ne pas committer.
- **P2 — Ciel « backlog figé » illustratif** : le seed `pending-articles.json`
  (3 articles synthétiques) n'est pas un export live ; la couverture réelle
  nécessite de relancer l'export contre un Postgres peuplé.
- **P3 — Plafond d'évolutivité (trade-off connu)** : `ConcurrentMessageLimit=1`
  sur le consumer `annotator` (`Program.cs`) — sérialise les appels LLM (un 20B
  local ne supporte pas le parallèle). Annoter ~2000 articles = lent. Décision
  documentée ; à évaluer en perf (batching/backpressure).
- **[à vérifier] — Règle In-Memory** : `claude.md` interdit l'In-Memory hors
  tests. Non vérifié cette session (à scanner : `InMemory`/`:memory:` en prod).

## 3. Tests qui échouent

`dotnet test src/backend/NetJournal.sln --no-build` :

| Suite | Résultat |
|-------|----------|
| `Shared.Unit.Tests` | ✅ 4/4 |
| `Search.Unit.Tests` | ✅ 10/10 |
| `Annotator.Unit.Tests` | ✅ 2/2 |
| `Collector.Unit.Tests` | ✅ 9/9 |
| `Shared.Integration.Tests` | ✅ 5/5 |
| `Annotator.Integration.Tests` | ✅ 6/6 (48 s, replay LLM réel) |
| `Search.Integration.Tests` | ✅ **1/1** (corrigé — voir note ci-dessous) |

**Échec initial** (état de départ, avant correction) :
`IndexerIntegrationTests.SearchQuery_ShouldReturnFacets_FromOpenSearch`.
Le symptôme de départ était `Bind for 0.0.0.0:9200 failed: port is already
allocated` (conteneur dev OrbStack sur 9200). **Mais la cause racine n'était PAS
« seulement environnementale »** (verdict ancien, faux — corrigé au §⚠️ en tête).
Deux bugs de code :

1. `IndexerIntegrationTests.cs:56` `.WithPortBinding(9200, osHostPort)` —
   signature Testcontainers = `(external/host, internal/container)` → host pinné
   à 9200, l'override `TEST_OPENSEARCH_HOST_PORT` était **inopérant**. → corrigé
   `.WithPortBinding(osHostPort, 9200)`.
2. Après le port corrigé, l'échec basculait sur `Expected result.Hits to contain
   1 item(s), but found 0` : le test construisait `new SearchRepository(options)`
   **sans URL** → le handler interrogeait le OpenSearch **dev** `:9200` au lieu
   du conteneur Testcontainers `:9211` où le doc était indexé. → corrigé en
   passant `_osUrl` (URL du conteneur) au `SearchRepository`.

**État courant** : `TEST_OPENSEARCH_HOST_PORT=9211 dotnet test
src/backend/NetJournal.sln` → **0 échec / 37 tests**. L'override d'env est
maintenant **fonctionnel** : en CI 9200 est libre (défaut ok) ; en local, on
pose `TEST_OPENSEARCH_HOST_PORT=<port-libre>` pour éviter le conflit avec le
conteneur dev. CI ne change pas de comportement (défaut 9200 reste libre là-bas).

## 4. Plan de développement (ordre par priorité + portes)

- **Phase P0 — Verre vert.**
  - P0-a Test OpenSearch : **FAIT** (session 2026-11-08) — **2 bugs de code
    corrigés** (ancien « déjà protégé / pas de code » était faux) :
    (a) swap d'args `WithPortBinding` → l'override env était inopérant ;
    (b) handler pointait le OpenSearch dev `:9200` au lieu du conteneur
    Testcontainers → 0 hits. Preuve : `dotnet test …sln` → 0 échec / 37 tests.
  - P0-b `AnnotateHandler` : le swallow LLM→`EntityMetadata.Empty` est
    **intentionnel** (découpler l'enrichissement de la liveness pipeline,
    commenté en code). Le vrai défaut = **silence** (`Console.WriteLine`,
    pas de visibilité/alerting). Correctif minimal = router la warning sur
    `ILogger`/Serilog (compteur/health optionnel). *Judgment call sur un design
    volontaire : à confirmer avant modification.*
  - **Porte** : `dotnet test` complet **0 échec** (opérationnel P0-a), sortie
    conservée en preuve.
- **Phase P1 — Rigueur.**
  - Unifier le logging sur Serilog.
  - Hygiène : `Library/` → `.gitignore` ; nettoyer caches `.nuget/` inattendus.
  - **Porte** : build 0 erreur + suite verte + `git status` propre (hors features).
- **Phase P2 — Doc & sécurité.**
  - Resynchroniser `NETJOURNAL_TECH_GUIDE.md` / `README.md` / `SECURITY_REPORT.md`
    (§6). Re-audit sécurité (XXE déjà corrigé en `1532a26` ; valider OpenSearch
    query validation + secrets k8s).
  - **Porte** : aucune vulnérabilité high ouverte.
- **Phase P3 — Perf (optionnel).**
  - Étude du plafond LLM séquentiel : batching / backpressure sans casser la
    « Business gate » e2e. **Porte** : mesure ≥ baseline (benchmark conservé).

## 5. Équipe d'agents spécialisés + répartition

| Agent | Rôle (Ruflo/SWARC) | Tâches |
|-------|--------------------|--------|
| **Coordinator** | `ruflo-swarm:coordinator` / orchestrator | Séquence les portes, vérifie chaque preuve (commande + sortie), garde le mission record à jour |
| **Architect** | `ruflo-core` architecture | Audit frontières clean-arch + split CQRS (IArticleCommand/Query/Repo), rédiger les ADR |
| **Tester/QA** | `swarm/testing` tdd-london-swarm + production-validator | P0-a (port 9200), étendre couverture fixture, verrou « suite verte » |
| **Coder** | `ruflo-core:coder` | P0-b (compteur/health à la place du swallow), unifier Serilog, hygiène |
| **Security** | `security-reviewer` / `security-manager` | Re-audit XXE/OpenSearch/secrets k8s, aucune high ouverte |
| **Perf** | `performance-engineer` | P3 plafond LLM séquentiel, mesures vs baseline |
| **Docs** | `doc-updater` | §6 sync docs |

**Répartition des tâches** (dépendances) :
1. Tester (P0-a) ‖ Architect (ADR) — parallèle.
2. Coder (P0-b + Serilog + hygiène) — après Architect (frontières figées).
3. Tester (vérif suite verte) — après Coder → **porte P0**.
4. Docs ‖ Security — après porte P0 (parallèle).
5. Perf — dernier, indépendant, optionnel.
**Vérification** : chaque tâche = preuve (commande + sortie) enregistrée dans le
mission ; portes = build + suite verte ; security gate = 0 high.

## 6. Mises à jour documentation (liste, à exécuter par Docs)

- `NETJOURNAL_TECH_GUIDE.md` : (a) retirer le service fictif `NetJournal.Indexer`
  → noter `IndexerConsumer` dans `Search` ; (b) `Ollama` → endpoint compatible
  OpenAI / LM Studio (`Llm:Endpoint`), mentionner suppression `k8s/13-ollama.yaml`.
- `README.md` : aligner sur l'état courant (services, stack, e2e full).
- `SECURITY_REPORT.md` (untracked) : intégrer à l'arbo (ou `.gitignore` si cru) ;
  mettre à jour après re-audit.
- `…/fixtures/README.md` : déjà à jour (art 0) — ne pas casser.
- Ajouter ce fichier `docs/ruflo-analysis-2026-11-08.md` au sommaire si pertinent.

## 7. Preuves sécurité + architecture (audit lecture, fait par le coordonnateur)

> Équipe d'agents **bloquée** : le classifieur de sécurité `qwen3.8` est
> indisponible (bloque Bash/Agent/MCP). Les 2 audits en lecture ont donc été
> faits par le coordonnateur via `Read`. Ré-lancer les agents au rétablissement.

### Sécurité (validation des claims de commit `1532a26`)
- **XXE — CONFIRMED durci** `RssReader.cs:24-30` : `DtdProcessing.Prohibit`,
  `XmlResolver=null`, `MaxCharactersFromEntities=1024`, `MaxCharactersInDocument=5MB`,
  cap bytes. Parse via `SyndicationFeed.Load`. ✅
- **Fail-fast creds — CONFIRMÉ (3 services, re-vérifié session 2026-11-08)** :
  - `NetJournal.Annotator/Program.cs:24-39` : `throw` si `ConnectionStrings:Postgres`/`RabbitMQ` absents hors `Development`.
  - `NetJournal.Collector/Program.cs:23-34` : idem Postgres/RabbitMQ.
  - `NetJournal.Search/Program.cs:32-62` : idem OpenSearch/Postgres/RabbitMQ
    **+ `Authentication:ApiKey` (32-33, 126-149), compare constant-time `CryptographicOperations.FixedTimeEquals` — pas de timing leak**.
  → Les 3 services échouent au démarrage sans leur config serveur. NE **PLUS** NEEDS-REVIEW.
- **Parser LLM — CONFIRMÉ protégé** `LlmClient.cs:126-134` : `try/catch`
  `JsonException` → `EntityMetadata.Empty`. Conteneur anti-injection de prompt
  via `<article_content>` (LlmClient.cs:98). MAIS **même motif « swallow »
  silencieux** (`Console.WriteLine`, pas d'alerte) que `AnnotateHandler`.
  `ExtractJsonObject` (207-218) = scan naïf `IndexOf('{')`/`LastIndexOf('}')`
  — OK pour le fallback, peut attraper la mauvaise accolade si le texte a des
  accolades parasites.
- **Validation requête OpenSearch — CONFIRMÉ SAFE (re-vérifié session 2026-11-08)** :
  `SearchQueryValidator.cs` (validation d'entrée : query ≤300, rejet `\0`, dates
  parse, facettes ≤50 valeurs / ≤100 chars) **+ `SearchRepository.SearchAsync`**
  construit la requête en **DSL typé** (`.Bool()/.MultiMatch()/.Terms()/.DateRange()`) —
  l'input utilisateur (`query.Query`, `query.Companies`…) est passé en **paramètre**
  du builder, **jamais interpolé en string**. L'OpenSearch.Client gère l'échappement.
  **Aucune surface d'injection DSL**. NE **PLUS** NEEDS-REVIEW.

### Architecture (règle anti-fuite tiers)
- **`ILlmClient` → `Application/`** ✅ couche correcte (abstraction remonte,
  impl `LlmClient` reste en Infrastructure qui a `using OpenAI` — autorisé,
  c'est le wrapper).
- **`AnnotatorPostgresRepository` supprimé** → réutilise
  `PostgresArticleRepository`/`IArticleQuery` de Shared ✅ (autorise l'export
  fixture, art 0).
- **`AnnotateHandler`** importe `MassTransit` (`IPublishEndpoint`) = interface
  framework **autorisée** par la règle (pas `RabbitMQ.Client` brut) — OK.
- **NÉCESSITE-REVIEW** : non possible de `grep` toutes les couches `Application/`
  pour usages interdits (`Npgsql/Dapper/OpenSearch.Client/RabbitMQ.Client`) —
  classifieur bloqué (pas de Bash/Grep). Les fichiers relus ne montrent aucune
  fuite ; confirmation globale à faire au rétablissement.
- **Logging incohérent — CONFIRMÉ (2 endroits)** : `AnnotateHandler.cs:32`
  + `LlmClient.cs:132` écrivent en `Console.WriteLine` alors que l'app utilise
  Serilog → P1.

## 8. Coordonn & vérification

- Mission `msn_a8a2b159…` était **cancelled** (plan SPARC générique t1–t15,
  décalé de la demande). Tâche 0 re-enregistrée avec preuve
  (`task-1794127750018-2okhvi`, `completed`).
- Pour **lancer** l'équipe (§5) = engagement lourd (tokens + infra : il faut
  Postgres `:5432` et/ou OpenSearch Testcontainers sans conflit 9200).
  À confirmer par le user avant exécution (voir message).
