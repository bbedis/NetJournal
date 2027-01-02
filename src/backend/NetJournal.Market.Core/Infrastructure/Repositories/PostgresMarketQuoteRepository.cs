using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketQuoteRepository"/>. Npgsql confined here
/// (rule I1). The upsert is idempotent on (instrument_id, quote_date): re-collection rewrites
/// the row instead of duplicating it, so an interrupted run can resume safely.
/// </summary>
public sealed class PostgresMarketQuoteRepository(string connectionString) : IMarketQuoteRepository
{
    static PostgresMarketQuoteRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class QuoteRow
    {
        public Guid Id { get; set; }
        public Guid InstrumentId { get; set; }
        public DateOnly QuoteDate { get; set; }
        public decimal? Open { get; set; }
        public decimal? High { get; set; }
        public decimal? Low { get; set; }
        public decimal Close { get; set; }
        public long? Volume { get; set; }
        public string? Currency { get; set; }
        public string Provider { get; set; } = "";
        public DateTime CollectedAt { get; set; }
    }

    public async Task UpsertAsync(MarketQuote quote, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(quote);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_quote (id, instrument_id, quote_date, open, high, low, close,
                volume, currency, provider, collected_at)
            VALUES (@Id, @InstrumentId, @QuoteDate, @Open, @High, @Low, @Close,
                @Volume, @Currency, @Provider, @CollectedAt)
            ON CONFLICT (instrument_id, quote_date) DO UPDATE SET
                open = EXCLUDED.open,
                high = EXCLUDED.high,
                low = EXCLUDED.low,
                close = EXCLUDED.close,
                volume = EXCLUDED.volume,
                currency = EXCLUDED.currency,
                provider = EXCLUDED.provider,
                collected_at = EXCLUDED.collected_at";

        await conn.ExecuteAsync(sql, quote).ConfigureAwait(false);
    }

    public async Task<IEnumerable<MarketQuote>> GetByInstrumentAsync(Guid instrumentId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_quote
            WHERE instrument_id = @InstrumentId
            ORDER BY quote_date DESC";

        var rows = await conn.QueryAsync<QuoteRow>(sql, new { InstrumentId = instrumentId }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<MarketQuote?> GetLatestBeforeAsync(
        Guid instrumentId, DateOnly before, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // One row, not the instrument's whole history: this runs per fetched quote, and a
        // five-year instrument holds thousands of rows.
        const string sql = @"
            SELECT * FROM market_quote
            WHERE instrument_id = @InstrumentId AND quote_date < @Before
            ORDER BY quote_date DESC
            LIMIT 1";

        var row = await conn
            .QueryAsync<QuoteRow>(sql, new { InstrumentId = instrumentId, Before = before })
            .ConfigureAwait(false);

        return row.FirstOrDefault() is { } found ? MapFrom(found) : null;
    }

    public async Task<int> CountCollectedSinceAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Derived quota accounting (plan decision #6): rows collected in the window.
        const string sql = "SELECT COUNT(*) FROM market_quote WHERE collected_at >= @Since";

        return await conn.ExecuteScalarAsync<int>(sql, new { Since = sinceUtc }).ConfigureAwait(false);
    }

    private static MarketQuote MapFrom(QuoteRow row) => new(
        row.Id, row.InstrumentId, row.QuoteDate, row.Open, row.High, row.Low, row.Close,
        row.Volume, row.Currency, row.Provider, row.CollectedAt);
}