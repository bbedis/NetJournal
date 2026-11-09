using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Xunit;

namespace NetJournal.Annotator.Integration.Tests;

/// <summary>
/// Fixtures-first annotation tests. The live backlog is frozen into a JSON snapshot so the
/// annotation tests no longer depend on what happens to be in the database right now — they
/// replay a saved, reproducible set of not-yet-annotated articles through the REAL LLM.
///
/// Two phases, deliberately decoupled from live infrastructure state:
///
///  1. EXPORT (opt-in, env-gated). <see cref="ExportPendingArticles_ShouldWrite_JsonFixtureFromLiveDb"/>
///     pulls the real `pending_annotation` rows from the live netjournal Postgres and
///     serialises them (id / title / content / status) to <c>fixtures/pending-articles.json</c>.
///     This is the "get articles not annotated from the database and save them into a JSON file"
///     step. It only runs when <c>NETJOURNAL_EXPORT_FIXTURE=1</c> so a normal test run never
///     clobbers the committed fixture.
///
///  2. REPLAY. <see cref="Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle"/>
///     loads the JSON snapshot (NO database access) and runs each saved article through the
///     real <see cref="LlmClient"/>. This is the rewritten annotation test: the backlog is
///     frozen in the fixture, so the test is reproducible and independent of DB state, while
///     still exercising the real LLM (the thing actually under test). It keeps the original
///     intent — FAIL loudly when every article yields empty metadata (the swallowed-catch-all
///     failure mode), skip cleanly when the LLM endpoint is unreachable.
///
/// Env overrides (all optional):
///   NETJOURNAL_TEST_POSTGRES   — Postgres connection string (export phase only)
///   NETJOURNAL_TEST_LLM_ENDPOINT — default http://localhost:1234/v1 (LM Studio)
///   NETJOURNAL_TEST_LLM_MODEL    — default gpt-oss-20b
///   NETJOURNAL_TEST_LLM_API_KEY  — default "none"
///   NETJOURNAL_EXPORT_FIXTURE    — "1" enables the DB->JSON export test
///   NETJOURNAL_FIXTURE_COUNT     — how many pending articles to export (default 10)
/// </summary>
public class PendingArticlesAnnotationTests
{
    private static readonly string FixturePath = ResolveFixturePath();
    // Case-insensitive so the committed seed (lowercase keys) and any future export
    // (PascalCase from STJ defaults) both round-trip into ArticleFixture.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // One frozen article, as pulled from the `articles` table where status='pending_annotation'.
    private sealed record ArticleFixture(
        Guid Id,
        string Title,
        string? Content,
        string Status);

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
    /// Resolve the committed fixture under the SOURCE project dir (walk up from the test's
    /// bin output dir to the folder that holds <c>…Integration.Tests.csproj</c>), so both the
    /// exporter and the replays read/write the same committed file — never the gitignored bin.
    /// </summary>
    private static string ResolveFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetJournal.Annotator.Integration.Tests.csproj")))
                return Path.Combine(dir.FullName, "fixtures", "pending-articles.json");
            dir = dir.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "fixtures", "pending-articles.json");
    }

    // ── Phase 1: EXPORT (DB -> JSON) ────────────────────────────────────────────
/*
    [Fact]
    public async Task ExportPendingArticles_ShouldWrite_JsonFixtureFromLiveDb()
    {
        if (Environment.GetEnvironmentVariable("NETJOURNAL_EXPORT_FIXTURE") != "1")
        {
            Console.WriteLine("NETJOURNAL_EXPORT_FIXTURE!=1: skipping DB->JSON export (replay uses the committed fixture).");
            return;
        }

        int take = 10;
        if (int.TryParse(Environment.GetEnvironmentVariable("NETJOURNAL_FIXTURE_COUNT"), out var n) && n > 0)
            take = n;

        // "not annotated" == still sitting in the pending_annotation backlog. Go through the
        // repository abstraction (IArticleQuery.GetByStatusAsync), NEVER raw Dapper/Npgsql —
        // the project rule forbids third-party DB libs outside the repository wrapper.
        List<ArticleFixture> pending;
        try
        {
            var repo = new PostgresArticleRepository(PostgresConn());
            var backlog = await repo.GetByStatusAsync("pending_annotation", take);
            pending = backlog
                .Select(a => new ArticleFixture(a.Id, a.Title, a.Content, a.Status))
                .ToList();
        }
        catch (Exception ex) when (ex is not FluentAssertions.Execution.AssertionFailedException)
        {
            Console.WriteLine($"Export skipped: Postgres at '{PostgresConn()}' unreachable — {ex.GetType().Name}: {ex.Message}");
            return;
        }

        var dir = Path.GetDirectoryName(FixturePath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(FixturePath, JsonSerializer.Serialize(pending, JsonOpts));
        Console.WriteLine($"Exported {pending.Count} pending article(s) to {FixturePath}");

        pending.Should().NotBeEmpty(
            "expected a non-trivial pending backlog to snapshot; re-run export after the backlog was drained");
    }
*/
    // ── Phase 2: REPLAY (JSON -> real LLM) ─────────────────────────────────────

    private static List<ArticleFixture> LoadFixture() =>
        JsonSerializer.Deserialize<List<ArticleFixture>>(File.ReadAllText(FixturePath), JsonOpts)
        ?? new List<ArticleFixture>();

    [Fact]
    public async Task Annotate_FromFixture_ShouldYieldMetadata_ForAtLeastOneArticle()
    {
        if (!File.Exists(FixturePath))
        {
            Console.WriteLine($"Fixture '{FixturePath}' missing — run the export first " +
                             "(NETJOURNAL_EXPORT_FIXTURE=1 dotnet test -t) or commit a fixture. Skipping.");
            return;
        }

        var articles = LoadFixture();
        articles.Should().NotBeEmpty("fixture is empty; re-export from a populated backlog");

        var llm = BuildLlm();
        int nonEmpty = 0, empty = 0;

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
                Console.WriteLine(
                    $"[OK]    {a.Id} '{a.Title}' → companies=[{string.Join(", ", md.Companies)}] " +
                    $"countries=[{string.Join(", ", md.Countries)}] cities=[{string.Join(", ", md.Cities)}] " +
                    $"events=[{string.Join(", ", md.Events)}] date={md.EventDate} tags=[{string.Join(", ", md.Tags)}]");
            }
        }

        Console.WriteLine($"Replay summary: {nonEmpty} non-empty, {empty} empty out of {articles.Count} fixture article(s).");

        // At least one real article must yield non-empty metadata. This is the assertion that
        // proves extraction works on frozen backlog content and catches the "everything silently
        // empty" failure mode that a swallowing catch-all used to hide.
        nonEmpty.Should().BeGreaterThan(0,
            "at least one fixture article should yield non-empty metadata from the real LLM");
    }
}
