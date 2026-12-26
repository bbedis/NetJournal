using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Domain.Messages;

namespace NetJournal.Market.Application;

/// <summary>
/// The one way a market change is announced. Best-effort by design: this runs after the work it
/// describes has already succeeded, so a broker that is down costs the console its freshness and
/// nothing more — it must never fail a collection run or an article pass.
/// </summary>
public static class MarketChanges
{
    public const string Collect = "collect";
    public const string Backfill = "backfill";
    public const string Articles = "articles";
    public const string Regenerated = "regenerated";
    public const string Review = "review";

    public static async Task NotifyAsync(
        IPublishEndpoint publisher, ILogger logger, string source, CancellationToken ct)
    {
        try
        {
            await publisher.Publish(new MarketChangedMessage(source), ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Market change '{Source}' could not be published — open consoles stay stale until they reload",
                source);
        }
    }
}