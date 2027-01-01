using MassTransit;
using Microsoft.AspNetCore.SignalR;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Search.Infrastructure.Messaging;

/// <summary>
/// The only place a completed news batch becomes a push. The Indexer and the Annotator publish
/// <see cref="ArticlesBatchIndexed"/> best-effort and never touch SignalR; this consumer is the
/// hinge between the two, which is why it lives in the API process: it is the one holding the
/// hub. Same shape as <c>MarketChangedConsumer</c> on the market side.
/// </summary>
public class ArticlesBatchIndexedConsumer(
    IHubContext<NewsHub> hub,
    ILogger<ArticlesBatchIndexedConsumer> logger) : IConsumer<ArticlesBatchIndexed>
{
    public async Task Consume(ConsumeContext<ArticlesBatchIndexed> context)
    {
        logger.LogDebug("Broadcasting batch {BatchId} ({Total} treated articles) to connected apps",
            context.Message.BatchId, context.Message.TotalCount);

        // One data argument, fixed lowercase keys: a dictionary's keys survive any serializer
        // naming policy — unlike an object's property names, whose casing on the wire I cannot
        // certify. SendAsync is the ClientProxyExtensions overload forwarding to the single
        // IClientProxy member SendCoreAsync — the same call the market hub makes.
        await hub.Clients.All.SendAsync(
            NewsHub.ArticlesNew,
            new Dictionary<string, object>
            {
                ["batchId"] = context.Message.BatchId.ToString(),
                ["count"] = context.Message.TotalCount,
            },
            context.CancellationToken);
    }
}