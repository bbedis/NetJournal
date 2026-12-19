using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketInstrumentRepository"/>. Npgsql confined here
/// (rule I1). <see cref="GetDueAsync"/> backs the collect scheduler's per-provider selection:
/// enabled instruments whose persisted cooldown has expired (or never set).
/// </summary>
public sealed class PostgresMarketInstrumentRepository(string connectionString) : IMarketInstrumentRepository
{
    static PostgresMarketInstrumentRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class InstrumentRow
    {
        public Guid Id { get; set; }
        public string Symbol { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public string? Continent { get; set; }
        public string? Country { get; set; }
        public string? Currency { get; set; }
        public Guid ProviderId { get; set; }
        public string FetchFrequency { get; set; } = "daily";
        public bool Enabled { get; set; }
        public DateTime? LastFetchedAt { get; set; }
        public DateTime? NextAttemptAt { get; set; }
        public string? MarketTz { get; set; }
        public TimeOnly? MarketClose { get; set; }
    }

    public async Task<MarketInstrument?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<InstrumentRow>(
            "SELECT * FROM market_instrument WHERE id = @Id", new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<MarketInstrument>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var rows = await conn.QueryAsync<InstrumentRow>(
            "SELECT * FROM market_instrument ORDER BY symbol").ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<MarketInstrument>> GetByProviderAsync(Guid providerId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var rows = await conn.QueryAsync<InstrumentRow>(
            "SELECT * FROM market_instrument WHERE provider_id = @ProviderId ORDER BY symbol",
            new { ProviderId = providerId }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<MarketInstrument>> GetDueAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Persisted cooldown gate (same shape as source_cache): NULL = eligible now.
        const string sql = @"
            SELECT * FROM market_instrument
            WHERE enabled = TRUE
              AND (next_attempt_at IS NULL OR next_attempt_at <= @Now)
            ORDER BY symbol";

        var rows = await conn.QueryAsync<InstrumentRow>(sql, new { Now = nowUtc }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task InsertAsync(MarketInstrument instrument, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_instrument (id, symbol, name, kind, continent, country, currency,
                provider_id, fetch_frequency, enabled, last_fetched_at, next_attempt_at,
                market_tz, market_close)
            VALUES (@Id, @Symbol, @Name, @Kind, @Continent, @Country, @Currency,
                @ProviderId, @FetchFrequency, @Enabled, @LastFetchedAt, @NextAttemptAt,
                @MarketTz, @MarketClose)";

        await conn.ExecuteAsync(sql, instrument).ConfigureAwait(false);
    }

    public async Task UpdateAsync(MarketInstrument instrument, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // market_tz / market_close are deliberately NOT in the SET list: they are seed-managed
        // and the admin update path (UpdateInstrumentCommand) does not carry them — including
        // them here would let every admin edit wipe the session hours the collect gate needs.
        const string sql = @"
            UPDATE market_instrument
            SET symbol = @Symbol, name = @Name, kind = @Kind, continent = @Continent,
                country = @Country, currency = @Currency, provider_id = @ProviderId,
                fetch_frequency = @FetchFrequency, enabled = @Enabled,
                last_fetched_at = @LastFetchedAt, next_attempt_at = @NextAttemptAt, updated_at = now()
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, instrument).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await conn.ExecuteAsync("DELETE FROM market_instrument WHERE id = @Id", new { Id = id }).ConfigureAwait(false);
    }

    private static MarketInstrument MapFrom(InstrumentRow row) => new(
        row.Id, row.Symbol, row.Name, row.Kind, row.Continent, row.Country, row.Currency,
        row.ProviderId, row.FetchFrequency, row.Enabled, row.LastFetchedAt, row.NextAttemptAt,
        row.MarketTz, row.MarketClose);
}