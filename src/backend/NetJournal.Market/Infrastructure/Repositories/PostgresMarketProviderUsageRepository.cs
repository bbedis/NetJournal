using Dapper;
using NetJournal.Market.Domain.Abstractions;
using Npgsql;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketProviderUsageRepository"/>. Npgsql confined
/// here (rule I1). The increment is an upsert so the first attempt of the day creates the row.
/// </summary>
public sealed class PostgresMarketProviderUsageRepository(string connectionString) : IMarketProviderUsageRepository
{
    static PostgresMarketProviderUsageRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public async Task<int> CountCallsAsync(Guid providerId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT COALESCE(SUM(calls), 0) FROM market_provider_usage
            WHERE provider_id = @ProviderId AND usage_date BETWEEN @From AND @To";

        return await conn.ExecuteScalarAsync<int>(sql, new { ProviderId = providerId, From = from, To = to }).ConfigureAwait(false);
    }

    public async Task RecordCallAsync(Guid providerId, DateOnly day, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_provider_usage (provider_id, usage_date, calls)
            VALUES (@ProviderId, @Day, 1)
            ON CONFLICT (provider_id, usage_date) DO UPDATE SET calls = market_provider_usage.calls + 1";

        await conn.ExecuteAsync(sql, new { ProviderId = providerId, Day = day }).ConfigureAwait(false);
    }
}