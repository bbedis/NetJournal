using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketInstrumentSourceRepository"/>. Npgsql confined
/// here (rule I1).
/// </summary>
public sealed class PostgresMarketInstrumentSourceRepository(string connectionString) : IMarketInstrumentSourceRepository
{
    static PostgresMarketInstrumentSourceRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class SourceRow
    {
        public Guid Id { get; set; }
        public Guid InstrumentId { get; set; }
        public Guid ProviderId { get; set; }
        public string ProviderSymbol { get; set; } = "";
        public int Position { get; set; }
    }

    public async Task<IEnumerable<MarketInstrumentSource>> GetByInstrumentAsync(Guid instrumentId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_instrument_source
            WHERE instrument_id = @InstrumentId
            ORDER BY position";

        var rows = await conn.QueryAsync<SourceRow>(sql, new { InstrumentId = instrumentId }).ConfigureAwait(false);

        return rows.Select(r => new MarketInstrumentSource(r.Id, r.InstrumentId, r.ProviderId, r.ProviderSymbol, r.Position)).ToList();
    }
}