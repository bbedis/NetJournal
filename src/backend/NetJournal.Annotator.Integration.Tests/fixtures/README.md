# Annotation fixtures

`pending-articles.json` holds a **frozen snapshot of not-yet-annotated articles**
(`articles.status = 'pending_annotation'`) so the annotation integration tests can replay
a reproducible backlog without touching the live database.

## Format

A JSON array of `ArticleFixture` objects (see `PendingArticlesAnnotationTests.cs`):

```json
[
  {
    "id": "11111111-1111-1111-1111-111111111111",
    "title": "…",
    "content": "…",
    "status": "pending_annotation"
  }
]
```

## How it is populated

The file is generated from the live `netjournal` Postgres by the
`ExportPendingArticles_ShouldWrite_JsonFixtureFromLiveDb` test, which is **opt-in**:

```bash
NETJOURNAL_EXPORT_FIXTURE=1 NETJOURNAL_FIXTURE_COUNT=10 \
  dotnet test src/backend/NetJournal.Annotator.Integration.Tests \
    --filter FullyQualifiedName~ExportPendingArticles -v n
```

It selects `WHERE status = 'pending_annotation' ORDER BY updated_at DESC LIMIT @Take`
and overwrites this file. The committed version here is a **representative seed** (real-world
financial/press excerpts, hand-curated) so the replay test is meaningful even before a live
export is run. Re-run the export any time the backlog changes.

## Who consumes it

`Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle` loads this file (no DB) and
runs each article through the **real** `LlmClient`. The LLM is still live — that is the thing
under test — but the *input* is frozen, making the test deterministic and independent of DB
state.
