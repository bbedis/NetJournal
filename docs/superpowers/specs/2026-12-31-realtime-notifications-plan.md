# Realtime notifications — plan (2026-12-31)

Design agreed in conversation 2026-12-31; this is the file list + test list per the SDD loop
(SPEC §1). The spec sections it amends are marked below and were updated in the same commit.

## What ships

1. **A batch id end-to-end (option C).** One `Guid` per collector cycle, stamped on every new
   `articles` row (`batch_id UUID NULL`). The pipeline carries it on the row; the Annotator and
   Indexer need no message-contract change (both reload the row by id).
2. **A completion check with two firing points.** A batch is *done* when no row of it is still
   in `pending_annotation`/`annotated`. That last transition is observed either by the Indexer
   (row → `indexed`) or by the Annotator (row → `failed`/`skipped` — terminal, never indexed),
   so **both** call one shared helper. When done, the helper publishes
   `ArticlesBatchIndexed(BatchId, TotalCount)` best-effort — `TotalCount` counts every treated
   row of the batch (indexed + failed + skipped), per the agreed semantics (5+5 of 10 → "10").
   A rare double-fire (both processes see the last transition) is tolerated: the message carries
   the BatchId and the client dedupes on it.
3. **The Search API hosts the news hub.** It gains the RabbitMQ leg it deliberately did not
   have (decision reversal, recorded in SPEC §4.3), `AddSignalR`, a `NewsHub` at `/hubs/news`
   pushing one event `articles:new` (batchId, count), and the consumer that hinges broker → hub
   — the exact shape of `MarketHub`/`MarketChangedConsumer`.
4. **netjournal-app listens on both hubs.** `@microsoft/signalr` (same ^11.0.0 as the admin
   console), one `RealtimeService` with two connections: news (`articles:new` → accumulating
   "N new articles" banner with **Go home** / dismiss, never interrupting a search in progress)
   and market (`market:changed` → on the Markets page only: silent data + AI-article refresh and
   a light "market data updated" toast; silence everywhere else).

## Files to touch

### Schema (both copies stay byte-identical, SPEC §5.2)
- `docker/init-db.sql` — `articles.batch_id UUID NULL` + `idx_articles_batch (batch_id, status)`.
- `k8s/10-postgres.yaml` — same column + index in the mirrored `01-init.sql` block.

### Backend — Shared
- `Domain/Entities/Article.cs` — trailing `Guid? BatchId = null` (optional positional; the five
  direct `new Article(...)` sites keep compiling; `Article.New` unchanged).
- `Domain/Entities/ArticlesBatchIndexed.cs` — new record `(Guid BatchId, int TotalCount)`.
- `Domain/Entities/BatchCounts.cs` — new record `(int Remaining, int Total)` (or fold into the
  repository method's return).
- `Infrastructure/Repositories/IArticleQuery.cs` — `Task<BatchCounts> CountBatchAsync(Guid batchId, ct)`.
- `Infrastructure/Repositories/PostgresArticleRepository.cs` — `batch_id` in the temp-table DDL,
  the Binary COPY, the merge SQL, `ArticleRow`, `MapFrom`; one `FILTER`-count query for
  `CountBatchAsync`. `UpdateAsync` writes only status/metadata/updated_at — it cannot clobber
  `batch_id` (verified).
- `Infrastructure/Notifications/BatchCompletion.cs` (new) — the static helper, shaped like
  `MarketChanges.NotifyAsync`: null batch → silent; remaining > 0 → silent; else publish
  best-effort (broker down = a missed notification and nothing more).

### Backend — Collector
- `Application/Handlers/CollectArticlesHandler.cs` — one `Guid` per cycle; stamp
  `articles.Select(a => a with { BatchId = batchId })` before `InsertUniqueAsync`.

### Backend — Annotator
- `Application/AnnotateHandler.cs` — after each **terminal** write (`skipped` no-body, `failed`
  body-fetch, `failed` LLM): call the helper with the row's `BatchId`. The success path does
  not (the row is `annotated`; the Indexer fires later).

### Backend — Indexer
- `Infrastructure/Messaging/IndexerConsumer.cs` — after the `"indexed"` update: helper call.

### Backend — Search (the reversal)
- `NetJournal.Search.csproj` — MassTransit.RabbitMQ package (10.* line, `dotnet add package`).
- `Program.cs` — RabbitMQ connection string (dev fallback like the Indexer's), `AddMassTransit` +
  consumer, `AddSignalR`, `MapHub<NewsHub>("/hubs/news")`. The "query-only, broker deliberately
  absent" comment is replaced by the decision note.
- `Infrastructure/Messaging/NewsHub.cs` (new) — `ArticlesNew = "articles:new"`, no hub methods.
- `Infrastructure/Messaging/ArticlesBatchIndexedConsumer.cs` (new) — the hinge; receive endpoint
  `articles-batch-indexed`; pushes `(batchId, count)` as two scalars (no object-casing surprise).

### Frontend — netjournal-app
- `package.json` — `@microsoft/signalr": "^11.0.0"` (matches the admin console).
- `src/app/core/realtime.service.ts` (new) — two connections (news + market), `connected` /
  `marketRevision` / `newArticles` signals, batch-id dedupe + accumulation, `onMarketChange`.
- `src/app/shared/components/new-articles-banner/` (new) — non-blocking: "N new articles" +
  **Go home** (navigate `/search`; if already there, re-run the search — affordance verified in
  `SearchStateService` at implementation time, `location.reload()` only as last resort) +
  dismiss. Mounted in `app.component`.
- `src/app/features/markets/markets.component.ts` — `market:changed` → silent reload of its
  existing load path + a light "market data updated" toast (auto-dismiss ~4 s).
- `src/app/app.config.ts` — start the connection at boot (provideAppInit or component).

### Docs
- `SPEC.md` — §2 diagram note, §3.2 row, §3.3 column, §4.1/§4.2/§4.3/§4.3b/§4.4 amendments,
  gap 33 (provider/instrument CRUD does not broadcast `market:changed` — agreed TODO, low
  priority, not in this change).
- `PROGRESS.md` — what shipped + test counts.

## Tests (xUnit + NSubstitute + FluentAssertions; frontend via `ng test`)

- `NetJournal.Shared.Unit.Tests` — `BatchCompletion`: fires at remaining 0 with the total,
  silent when remaining > 0, silent on null batch, swallows a publish failure.
- `NetJournal.Collector.Unit.Tests` — the handler stamps one batch id per cycle on inserted rows.
- `NetJournal.Annotator.Unit.Tests` — terminal outcomes call the completion check; success does
  not publish it directly.
- `NetJournal.Indexer.Unit.Tests` — the consumer calls the check after the indexed update.
- `NetJournal.Search.Unit.Tests` — the consumer pushes `articles:new` with (batchId, count);
  a broker failure does not escape `Consume`.
- `netjournal-app` — `realtime.service.spec.ts` (dedupe/accumulate/reconnect signals) and a
  banner spec; both under the `ng test` builder (memory: raw vitest fails templateUrl).

## Not in this change (agreed)

- `market:changed` broadcast from provider/instrument CRUD — recorded as gap 33, low priority.
- `batch_id` in the OpenSearch document — the app never reads it from search results; the
  column lives in Postgres only.
- K8s manifests / CI for the Search hub beyond the schema mirror (the Search Deployment already
  exists; its env needs `ConnectionStrings__RabbitMQ` — checked at implementation time).