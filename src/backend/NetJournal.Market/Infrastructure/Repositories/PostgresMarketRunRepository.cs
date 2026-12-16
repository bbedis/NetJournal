using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;
using System.Text.Json;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketRunRepository"/>. Npgsql confined here
/// (rule I1). The run row is opened before a pass and closed after (status + counts + errors
/// JSONB) — cron observability.
/// </summary>
public sealed class PostgresMarketRunRepository(string connectionString) : IMarketRunRepository
{
    static PostgresMarketRunRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class RunRow
    {
        public Guid Id { get; set; }
        public string RunMode { get; set; } = "";
        public DateTime StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public string Status { get; set; } = "";
        public int InstrumentsTotal { get; set; }
        public int QuotesWritten { get; set; }
        public string Errors { get; set; } = "[]";
    }

    public async Task InsertAsync(MarketRun run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_collection_run (id, run_mode, started_at, finished_at, status,
                instruments_total, quotes_written, errors)
            VALUES (@Id, @RunMode, @StartedAt, @FinishedAt, @Status,
                @InstrumentsTotal, @QuotesWritten, CAST(@Errors AS jsonb))";

        await conn.ExecuteAsync(sql, run).ConfigureAwait(false);
    }

    public async Task CompleteAsync(
        Guid id, DateTime finishedAtUtc, string status, int instrumentsTotal, int quotesWritten,
        string errorsJson, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_collection_run
            SET finished_at = @FinishedAt, status = @Status,
                instruments_total = @InstrumentsTotal, quotes_written = @QuotesWritten,
                errors = CAST(@Errors AS jsonb)
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new
        {
            Id = id,
            FinishedAt = finishedAtUtc,
            Status = status,
            InstrumentsTotal = instrumentsTotal,
            QuotesWritten = quotesWritten,
            Errors = errorsJson
        }).ConfigureAwait(false);
    }

    public async Task<MarketRun?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<RunRow>(
            "SELECT * FROM market_collection_run WHERE id = @Id", new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<MarketRun>> GetRecentAsync(int limit, CancellationToken ct = default)
    {
        if (limit <= 0)
            return Array.Empty<MarketRun>();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_collection_run
            ORDER BY started_at DESC
            LIMIT @Limit";

        var rows = await conn.QueryAsync<RunRow>(sql, new { Limit = limit }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    private static MarketRun MapFrom(RunRow row)
    {
        // Validate the stored JSON before mapping so a corrupt row fails loudly here instead of
        // surfacing later when the handler re-serialises it.
        using var doc = JsonDocument.Parse(row.Errors);
        return new MarketRun(
            row.Id, row.RunMode, row.StartedAt, row.FinishedAt, row.Status,
            row.InstrumentsTotal, row.QuotesWritten, row.Errors);
    }
}