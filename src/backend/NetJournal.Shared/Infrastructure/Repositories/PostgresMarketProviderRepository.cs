using Dapper;
using NetJournal.Shared.Domain.Entities;
using Npgsql;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketProviderRepository"/>. This is the only file
/// that may touch Npgsql for the provider concern (decoupling rule I1). Each call opens its own
/// connection (pool-managed): CRUD statements are one row each.
/// </summary>
public sealed class PostgresMarketProviderRepository(string connectionString) : IMarketProviderRepository
{
    // snake_case Postgres columns map to PascalCase C# properties via Dapper's opt-in
    // underscore matching (same convention as SourceCacheRepository in Shared).
    static PostgresMarketProviderRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class ProviderRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public string? AuthHeader { get; set; }
        public int? RatePerMin { get; set; }
        public int? RatePerDay { get; set; }
        public int? RatePerMonth { get; set; }
        public bool Enabled { get; set; }
        public int? CadenceMinutes { get; set; }
    }

    public async Task<MarketProvider?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<ProviderRow>(
            "SELECT * FROM market_provider WHERE id = @Id", new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<MarketProvider?> GetByNameAsync(string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<ProviderRow>(
            "SELECT * FROM market_provider WHERE name = @Name", new { Name = name }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<MarketProvider>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var rows = await conn.QueryAsync<ProviderRow>(
            "SELECT * FROM market_provider ORDER BY name").ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task InsertAsync(MarketProvider provider, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_provider (id, name, base_url, auth_header, rate_per_min, rate_per_day, rate_per_month, enabled)
            VALUES (@Id, @Name, @BaseUrl, @AuthHeader, @RatePerMin, @RatePerDay, @RatePerMonth, @Enabled)";

        await conn.ExecuteAsync(sql, provider).ConfigureAwait(false);
    }

    public async Task UpdateAsync(MarketProvider provider, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // cadence_minutes is deliberately absent from the SET list: the entity does not carry it
        // yet, and writing @CadenceMinutes here would null it on every admin edit.
        const string sql = @"
            UPDATE market_provider
            SET name = @Name, base_url = @BaseUrl, auth_header = @AuthHeader,
                rate_per_min = @RatePerMin, rate_per_day = @RatePerDay,
                rate_per_month = @RatePerMonth, enabled = @Enabled, updated_at = now()
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, provider).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await conn.ExecuteAsync("DELETE FROM market_provider WHERE id = @Id", new { Id = id }).ConfigureAwait(false);
    }

    private static MarketProvider MapFrom(ProviderRow row) => new(
        row.Id, row.Name, row.BaseUrl, row.AuthHeader,
        row.RatePerMin, row.RatePerDay, row.RatePerMonth, row.Enabled,
        row.CadenceMinutes);
}