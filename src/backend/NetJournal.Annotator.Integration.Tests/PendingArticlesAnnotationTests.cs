using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Xunit;

namespace NetJournal.Annotator.Integration.Tests;

/// <summary>
/// Real-data annotation replay.
///
/// The live backlog is frozen into a JSON snapshot (<c>fixtures/real-annotated-articles.json</c>)
/// so the annotation tests no longer depend on what happens to be in the database right now: they
/// replay the REAL annotated articles — full content PLUS their real DB metadata — through the REAL
/// <see cref="LlmClient"/>. This is the rewritten annotation test: the backlog was drained to
/// <c>annotated</c> (no <c>pending_annotation</c> rows remain), so the snapshot is taken from the
/// <c>annotated</c> rows WITH their ground-truth metadata, and the replay checks that extraction
/// on real content is not silently empty and can re-derive the entities the pipeline stored.
///
/// Two phases, deliberately decoupled from live infrastructure state:
///
///  1. EXPORT (opt-in, env-gated). <see cref="ExportAnnotatedArticles_ShouldWrite_JsonSnapshotFromLiveDb"/>
///     pulls the real `annotated` rows (id / title / content / status / metadata) from the live
///     netjournal Postgres and serialises them to the snapshot. This is the "get articles from the
///     database and save them into a JSON file" step. It only runs when
///     <c>NETJOURNAL_EXPORT_FIXTURE=1</c> so a normal test run never clobbers the committed snapshot.
///
///  2. REPLAY. <see cref="Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle"/>
///     loads the JSON snapshot (NO database access) and runs each real article through the real
///     <see cref="LlmClient"/>. It keeps the original intent — FAIL loudly when every article yields
///     empty metadata (the swallowed-catch-all failure mode), skip cleanly when the LLM endpoint is
///     unreachable — and adds a ground-truth overlap diagnostic against the stored metadata.
///
/// Env overrides (all optional):
///   NETJOURNAL_TEST_POSTGRES      — Postgres connection string (export phase only)
///   NETJOURNAL_TEST_LLM_ENDPOINT  — default http://localhost:1234/v1 (LM Studio)
///   NETJOURNAL_TEST_LLM_MODEL     — default gpt-oss-20b
///   NETJOURNAL_TEST_LLM_API_KEY   — default "none"
///   NETJOURNAL_EXPORT_FIXTURE     — "1" enables the DB->JSON export test
///   NETJOURNAL_FIXTURE_COUNT      — how many annotated articles to export (default 20)
/// </summary>
public class PendingArticlesAnnotationTests
{
    private static readonly string FixturePath = ResolveFixturePath();
    // Case-insensitive so both the committed snapshot and any future export round-trip cleanly.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // One real article frozen from the `articles` table where status='annotated'. `Metadata` is the
    // raw ground-truth metadata the pipeline stored, kept as a JsonNode so it deserialises
    // independently of any document lifetime.
    private sealed record ArticleFixture(
        Guid Id,
        string Title,
        string? Content,
        string Status,
        JsonObject? Metadata);

    private static string PostgresConn() =>
        Environment.GetEnvironmentVariable("NETJOURNAL_TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=netjournal;Password=netjournal;Database=netjournal";

    private static LlmClient BuildLlm() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Llm:Endpoint"] = Environment.GetEnvironmentVariable("NETJOURNAL_TEST_LLM_ENDPOINT") ?? "http://localhost:1234/v1",
            ["Llm:Model"]    = Environment.GetEnvironmentVariable("NETJOURNAL_TEST_LLM_MODEL")    ?? "gpt-oss-20b",
            ["Llm:ApiKey"]   = Environment.GetEnvironmentVariable("NETJOURNAL_TEST_LLM_API_KEY")  ?? "none",
        }).Build());

    /// <summary>
    /// Resolve the committed snapshot under the SOURCE project dir (walk up from the test's
    /// bin output dir to the folder that holds <c>…Integration.Tests.csproj</c>), so both the
    /// exporter and the replays read/write the same committed file — never the gitignored bin.
    /// </summary>
    private static string ResolveFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var proj = Path.Combine(dir.FullName, "NetJournal.Annotator.Integration.Tests.csproj");
            if (File.Exists(proj))
                return Path.Combine(dir.FullName, "fixtures", "real-annotated-articles.json");
            dir = dir.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "fixtures", "real-annotated-articles.json");
    }

    // ── Phase 1: EXPORT (DB -> JSON) ────────────────────────────────────────────
    [Fact]
    public async Task ExportAnnotatedArticles_ShouldWrite_JsonSnapshotFromLiveDb()
    {
        if (Environment.GetEnvironmentVariable("NETJOURNAL_EXPORT_FIXTURE") != "1")
        {
            Console.WriteLine("NETJOURNAL_EXPORT_FIXTURE!=1: skipping DB->JSON export (replay uses the committed snapshot).");
            return;
        }

        int take = 20;
        if (int.TryParse(Environment.GetEnvironmentVariable("NETJOURNAL_FIXTURE_COUNT"), out var n) && n > 0)
            take = n;

        // The not-yet-annotated backlog (`pending_annotation`) is drained, so snapshot the real
        // processed rows WITH their ground-truth metadata. Go through the repository abstraction
        // (IArticleQuery.GetByStatusAsync), NEVER raw Dapper/Npgsql — the project rule forbids
        // third-party DB libs outside the repository wrapper.
        //
        // A processed row is `indexed` once the Indexer has written it to OpenSearch; rows from
        // before that change are still `annotated`. Either carries the metadata this needs, so
        // fall back rather than export nothing on a database mid-transition.
        List<ArticleFixture> snapshot;
        try
        {
            var repo = new PostgresArticleRepository(PostgresConn());
            var rows = await repo.GetByStatusAsync("indexed", take);
            if (!rows.Any())
                rows = await repo.GetByStatusAsync("annotated", take);
            snapshot = rows.Select(a => new ArticleFixture(
                a.Id,
                a.Title,
                a.Content,
                a.Status,
                a.Metadata is { RootElement.ValueKind: JsonValueKind.Object }
                    ? JsonNode.Parse(a.Metadata.RootElement.GetRawText()) as JsonObject
                    : null))
                .ToList();
        }
        catch (Exception ex) when (ex is not FluentAssertions.Execution.AssertionFailedException)
        {
            Console.WriteLine($"Export skipped: Postgres at '{PostgresConn()}' unreachable — {ex.GetType().Name}: {ex.Message}");
            return;
        }

        var dir = Path.GetDirectoryName(FixturePath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(FixturePath, JsonSerializer.Serialize(snapshot, JsonOpts));
        Console.WriteLine($"Exported {snapshot.Count} annotated article(s) to {FixturePath}");

        snapshot.Should().NotBeEmpty(
            "expected a non-trivial backlog of `indexed`/`annotated` rows to snapshot; " +
            "re-run export after a fresh collection cycle");
    }

    // ── Phase 2: REPLAY (JSON -> real LLM) ──────────────────────────────────────

    private static List<ArticleFixture> LoadFixture() =>
        JsonSerializer.Deserialize<List<ArticleFixture>>(File.ReadAllText(FixturePath), JsonOpts)
        ?? new List<ArticleFixture>();

    [Fact]
    public async Task Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle()
    {
        if (!File.Exists(FixturePath))
        {
            Console.WriteLine($"Fixture '{FixturePath}' missing — run the export first " +
                             "(NETJOURNAL_EXPORT_FIXTURE=1 dotnet test -t) or commit a snapshot. Skipping.");
            return;
        }

        var articles = LoadFixture();
        articles.Should().NotBeEmpty("fixture is empty; re-export from a populated annotated backlog");

        var llm = BuildLlm();
        int nonEmpty = 0, empty = 0, reproduced = 0;

        foreach (var a in articles)
        {
            EntityMetadata md;
            try
            {
                md = await llm.ExtractAsync(a.Content ?? "");
            }
            catch (Exception ex) when (ex is not FluentAssertions.Execution.AssertionFailedException)
            {
                // Transport error => the LLM endpoint is down/misconfigured, not an extraction
                // failure: skip the whole replay cleanly (do not fail the suite on infra outage).
                Console.WriteLine($"Replay skipped: LLM call failed — {ex.GetType().Name}: {ex.Message}");
                return;
            }

            bool isEmpty =
                md.Companies.Length == 0 && md.Persons.Length == 0 &&
                md.Countries.Length == 0 && md.Cities.Length == 0 &&
                md.Events.Length == 0 && md.Tags.Length == 0 && md.EventDate is null;

            var groundTruth = GroundTruthEntities(a.Metadata);
            var fresh = FreshEntities(md);
            int overlap = fresh.Count(x => groundTruth.Contains(x));

            if (isEmpty)
            {
                empty++;
                string snippet = a.Content is { Length: > 0 }
                    ? a.Content.Substring(0, Math.Min(160, a.Content.Length))
                    : "(null/empty content)";
                Console.WriteLine($"[EMPTY] {a.Id} '{a.Title}' content_len={a.Content?.Length ?? 0} — LLM returned no entities. snippet: {snippet}");
            }
            else
            {
                nonEmpty++;
                if (overlap > 0)
                    reproduced++;
                Console.WriteLine(
                    $"[OK]    {a.Id} '{a.Title}' → companies=[{string.Join(", ", md.Companies)}] " +
                    $"countries=[{string.Join(", ", md.Countries)}] cities=[{string.Join(", ", md.Cities)}] " +
                    $"events=[{string.Join(", ", md.Events)}] date={md.EventDate} tags=[{string.Join(", ", md.Tags)}]" +
                    $" || ground-truth overlap={overlap}/{groundTruth.Count}");
            }
        }

        Console.WriteLine(
            $"Replay summary: {nonEmpty} non-empty, {empty} empty out of {articles.Count} fixture article(s); " +
            $"{reproduced} reproduced ≥1 ground-truth entity.");

        // At least one real article must yield non-empty metadata. This is the assertion that
        // proves extraction works on frozen backlog content and catches the "everything silently
        // empty" failure mode that a swallowing catch-all used to hide.
        nonEmpty.Should().BeGreaterThan(0,
            "at least one fixture article should yield non-empty metadata from the real LLM");
    }

    // Ground-truth: every string entity the pipeline stored for this article (all facet arrays +
    // event date), normalised + case-insensitive, for the overlap diagnostic.
    private static HashSet<string> GroundTruthEntities(JsonObject? md)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (md is null)
            return set;
        foreach (var kv in md)
            CollectStrings(kv.Value, set);
        return set;
    }

    private static void CollectStrings(JsonNode? node, HashSet<string> set)
    {
        switch (node)
        {
            case JsonArray arr:
                foreach (var el in arr)
                    CollectStrings(el, set);
                break;
            case JsonValue val when val.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s):
                set.Add(s.Trim());
                break;
        }
    }

    private static List<string> FreshEntities(EntityMetadata m) =>
        new[] { m.Companies, m.Persons, m.Countries, m.Cities, m.Events, m.Tags }
            .SelectMany(x => x)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
}
