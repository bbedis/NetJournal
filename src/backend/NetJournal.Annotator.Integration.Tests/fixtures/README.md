# Annotation fixtures

`real-annotated-articles.json` holds a **frozen snapshot of real annotated articles**
(`articles.status = 'annotated'`) — full content **plus the ground-truth metadata the pipeline
actually stored in Postgres** — so the annotation integration tests replay a reproducible,
DB-independent set through the real LLM and can compare the fresh extraction against what was
stored.

## Why this replaced `pending-articles.json`

`pending-articles.json` was a hand-curated **demo seed** (fake `a0000000-…` ids, ACME/Toyota
etc.) and it only carried `id / title / content / status` — no metadata, so it could never prove
the LLM reproduced real entities. The live backlog is drained (no `pending_annotation` rows
remain), so a snapshot of the *real* `annotated` rows with their metadata is the meaningful
fixture. `pending-articles.json` is kept as a legacy demo seed only; nothing consumes it.

## Format

A JSON array of `ArticleFixture` objects (see `PendingArticlesAnnotationTests.cs`):

```json
[
  {
    "Id": "3085106e-93e0-4cf5-a7fc-b5dbef4d059d",
    "Title": "Oil falls as Trump signals restraint on Iran …",
    "Content": "…full article body…",
    "Url": "…",
    "Status": "annotated",
    "Metadata": {
      "Companies": ["Iran", "Hormuz Shipping", "Reuters"],
      "Persons":   ["Donald J. Trump"],
      "Countries": ["US", "IR"],
      "Cities":    [],
      "Events":    ["Attaques de navigation dans le détroit d'Hormuz"],
      "Tags":      ["pétrole", "Iran", "Trump", "oil"],
      "EventDate": null
    }
  }
]
```

`Metadata` is the raw Postgres `jsonb` (PascalCase — `System.Text.Json` default). The replay
loads it case-insensitively and uses it as the **ground truth** for an overlap diagnostic.

## How it is populated

Generated from the live `netjournal` Postgres by the `ExportAnnotatedArticles_ShouldWrite_JsonSnapshotFromLiveDb`
test, which is **opt-in** (`NETJOURNAL_EXPORT_FIXTURE=1`) so a normal run never clobbers the
committed snapshot. It goes through `IArticleQuery.GetByStatusAsync("annotated", …)` — never raw
SQL:

```bash
NETJOURNAL_EXPORT_FIXTURE=1 NETJOURNAL_FIXTURE_COUNT=20 \
  dotnet test src/backend/NetJournal.Annotator.Integration.Tests \
    --filter FullyQualifiedName~ExportAnnotatedArticles
```

It selects `WHERE status = 'annotated' ORDER BY updated_at DESC LIMIT @Take`, keeps the real
`metadata`, and overwrites this file. Re-run the export any time the annotated set changes.

## Who consumes it

`Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle` loads the snapshot (no DB) and
runs each article through the **real** `LlmClient`. It asserts the extraction is not silently
empty (the swallowed-catch-all failure mode) and logs a per-article **ground-truth overlap** —
how many freshly extracted entities match the entities the pipeline stored — so the test proves
the LLM re-derives real entities on real content, not just that *some* array came back non-empty.
