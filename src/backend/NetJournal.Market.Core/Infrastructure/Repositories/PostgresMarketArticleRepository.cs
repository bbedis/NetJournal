using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;
using System.Text.Json;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketArticleRepository"/>. Npgsql confined here
/// (rule I1). UNIQUE(topic_key, language) makes regeneration idempotent — one row per topic
/// per language.
/// </summary>
public sealed class PostgresMarketArticleRepository(string connectionString) : IMarketArticleRepository
{
    static PostgresMarketArticleRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class ArticleRow
    {
        public Guid Id { get; set; }
        public string TopicKey { get; set; } = "";
        public string Language { get; set; } = "";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public string Status { get; set; } = "";
        public string Model { get; set; } = "";
        public string Instruments { get; set; } = "[]";
        public string NewsRefs { get; set; } = "[]";
        public DateTime? PublishedAt { get; set; }
        public DateTime? RegeneratingAt { get; set; }

        // Only the subject query selects these; every other query leaves them null.
        public decimal? MovePct { get; set; }
        public DateTime? SubjectSessionDate { get; set; }
    }

    public async Task InsertAsync(MarketArticle article, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(article);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_article (id, topic_key, language, title, body, status, model,
                instruments, news_refs)
            VALUES (@Id, @TopicKey, @Language, @Title, @Body, @Status, @Model,
                CAST(@Instruments AS jsonb), CAST(@NewsRefs AS jsonb))";

        await conn.ExecuteAsync(sql, article).ConfigureAwait(false);
    }

    public async Task<MarketArticle?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(
            "SELECT * FROM market_article WHERE id = @Id", new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<MarketArticle>> GetByTopicAsync(string topicKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topicKey);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_article
            WHERE topic_key = @TopicKey
            ORDER BY language";

        var rows = await conn.QueryAsync<ArticleRow>(sql, new { TopicKey = topicKey }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<MarketArticle>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_article
            ORDER BY generated_at DESC";

        var rows = await conn.QueryAsync<ArticleRow>(sql).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<MarketArticle>> GetPublishedAsync(
        string? language = null, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // The status predicate is this method's whole reason to exist: it has to run in the store,
        // so a public caller never depends on the full table arriving before the filter applies.
        const string sql = @"
            SELECT * FROM market_article
            WHERE status = 'published'
              AND (@Language IS NULL OR language = @Language)
            ORDER BY generated_at DESC";

        var rows = await conn
            .QueryAsync<ArticleRow>(sql, new { Language = language }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<MarketArticle?> GetPublishedByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Unpublished rows read as "not found" rather than as a row the caller must re-check.
        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(
            "SELECT * FROM market_article WHERE id = @Id AND status = 'published'",
            new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<ArticleSubject>> GetSubjectsAsync(
        string language, decimal minMovePct, int count, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(language);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // shortcut: the subject is parsed out of topic_key because market_article has no
        // instrument_id FK and stores its session date inside the same text column. It holds only
        // while the writer keeps emitting "{symbol}:{date}"; upgrade to real columns if the key
        // format ever changes. The instrument side is de-duplicated for the same reason:
        // market_instrument is UNIQUE (provider_id, symbol), so one ticker can exist on two
        // providers and an undeduplicated join would double a note.
        const string sql = @"
            WITH latest AS (
                -- One session per subject: the newest stored for it. BZ.F alone holds three,
                -- which would otherwise take three of the five slots.
                SELECT DISTINCT ON (split_part(topic_key, ':', 1))
                       split_part(topic_key, ':', 1)   AS symbol,
                       split_part(topic_key, ':', 2)::date AS session_date
                FROM market_article
                WHERE status = 'published'
                ORDER BY split_part(topic_key, ':', 1), split_part(topic_key, ':', 2)::date DESC
            ),
            moved AS (
                SELECT l.symbol, l.session_date,
                       (cur.close - prv.close) / prv.close * 100 AS move_pct
                FROM latest l
                -- The instrument that actually holds a print on the session. market_instrument is
                -- UNIQUE (provider_id, symbol), so one ticker can exist on two providers; picking
                -- one by id alone could choose the provider with no quotes and silently empty the
                -- rail. EXISTS + LIMIT 1 keeps it to exactly one, deterministically.
                JOIN LATERAL (
                    SELECT i.id FROM market_instrument i
                    WHERE i.symbol = l.symbol
                      AND EXISTS (SELECT 1 FROM market_quote q
                                  WHERE q.instrument_id = i.id AND q.quote_date = l.session_date)
                    ORDER BY i.id LIMIT 1
                ) inst ON TRUE
                JOIN market_quote cur
                  ON cur.instrument_id = inst.id AND cur.quote_date = l.session_date
                -- Inner on purpose: no previous close means no measurable move, and a subject
                -- whose move cannot be measured cannot clear the threshold.
                JOIN LATERAL (
                    SELECT q.close FROM market_quote q
                    WHERE q.instrument_id = inst.id AND q.quote_date < l.session_date
                    ORDER BY q.quote_date DESC LIMIT 1
                ) prv ON TRUE
            )
            SELECT a.*, m.move_pct, m.session_date AS subject_session_date
            FROM market_article a
            JOIN moved m
              ON split_part(a.topic_key, ':', 1) = m.symbol
             AND split_part(a.topic_key, ':', 2)::date = m.session_date
            WHERE a.status = 'published'
              AND a.language = @Language
              AND abs(m.move_pct) >= @MinMovePct
            ORDER BY m.session_date DESC, m.symbol
            LIMIT @Count";

        var rows = await conn
            .QueryAsync<ArticleRow>(
                sql, new { Language = language, MinMovePct = minMovePct, Count = count })
            .ConfigureAwait(false);

        return rows
            .Where(row => row.MovePct is not null && row.SubjectSessionDate is not null)
            .Select(row => new ArticleSubject(
                MapFrom(row), row.TopicKey.Split(':')[0],
                DateOnly.FromDateTime(row.SubjectSessionDate!.Value), row.MovePct!.Value))
            .ToList();
    }

    public async Task SetStatusAsync(Guid id, string status, DateTime? publishedAtUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET status = @Status, published_at = @PublishedAt
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, Status = status, PublishedAt = publishedAtUtc }).ConfigureAwait(false);
    }

    public async Task SetContentAsync(Guid id, string title, string body, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET title = @Title, body = @Body
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, Title = title, Body = body }).ConfigureAwait(false);
    }

    private static MarketArticle MapFrom(ArticleRow row)
    {
        // Validate the stored JSON before mapping so a corrupt row fails loudly here instead of
        // surfacing later when the handler re-serialises it.
        using var instruments = JsonDocument.Parse(row.Instruments);
        using var newsRefs = JsonDocument.Parse(row.NewsRefs);

        return new MarketArticle(
            row.Id, row.TopicKey, row.Language, row.Title, row.Body, row.Status, row.Model,
            row.Instruments, row.NewsRefs, row.PublishedAt, row.RegeneratingAt);
    }

    public async Task SetRegeneratingAsync(Guid id, DateTime? startedAtUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET regenerating_at = @StartedAtUtc
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, StartedAtUtc = startedAtUtc }).ConfigureAwait(false);
    }

    public async Task SetRegeneratedAsync(
        Guid id, string title, string body, string model,
        string instruments, string newsRefs, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET title = @Title,
                body = @Body,
                model = @Model,
                instruments = CAST(@Instruments AS jsonb),
                news_refs = CAST(@NewsRefs AS jsonb),
                generated_at = now(),
                regenerating_at = NULL
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new
        {
            Id = id, Title = title, Body = body, Model = model,
            Instruments = instruments, NewsRefs = newsRefs
        }).ConfigureAwait(false);
    }
}