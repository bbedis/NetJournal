using Dapper;
using NetJournal.Shared.Domain.Entities;
using Npgsql;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="ICollectorSourceRepository"/>. Npgsql and Dapper stay
/// confined here (decoupling rule I1). Columns are named explicitly rather than <c>SELECT *</c>
/// so a future column on the table cannot silently change what this returns.
/// </summary>
public sealed class PostgresCollectorSourceRepository(string connectionString) : ICollectorSourceRepository
{
    static PostgresCollectorSourceRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class SourceRow
    {
        public Guid Id { get; set; }
        public string Type { get; set; } = "";
        public string Url { get; set; } = "";
        public string? Name { get; set; }
        public int RateLimit { get; set; }
        public Guid? ProviderId { get; set; }
        public int? CadenceMinutes { get; set; }
        public string? CssSelector { get; set; }
        public string? ArticleXPath { get; set; }
        public bool Enabled { get; set; }
    }

    public async Task<IEnumerable<CollectorSource>> GetEnabledAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = """
            SELECT id, type, url, name, rate_limit, provider_id, cadence_minutes,
                   css_selector, article_xpath, enabled
            FROM collector_source
            WHERE enabled
            ORDER BY url
            """;

        var rows = await conn.QueryAsync<SourceRow>(sql).ConfigureAwait(false);

        return rows.Select(row => new CollectorSource(
            row.Id, row.Type, row.Url, row.Name, row.RateLimit, row.ProviderId,
            row.CadenceMinutes, row.CssSelector, row.ArticleXPath, row.Enabled)).ToList();
    }
}