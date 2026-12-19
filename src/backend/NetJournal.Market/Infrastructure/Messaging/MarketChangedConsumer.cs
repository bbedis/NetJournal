using MassTransit;
using Microsoft.AspNetCore.SignalR;
using NetJournal.Market.Domain.Messages;

namespace NetJournal.Market.Infrastructure.Messaging;

/// <summary>
/// The only place a market change becomes a push. Publishers never touch SignalR and the hub
/// never talks to a broker — this consumer is the hinge between the two, which is why it lives
/// in the API process: it is the one holding the hub.
/// </summary>
public class MarketChangedConsumer(
    IHubContext<MarketHub> hub,
    ILogger<MarketChangedConsumer> logger) : IConsumer<MarketChangedMessage>
{
    public async Task Consume(ConsumeContext<MarketChangedMessage> context)
    {
        logger.LogDebug("Broadcasting a market change to connected consoles: {Source}",
            context.Message.Source);

        await hub.Clients.All.SendAsync(
            MarketHub.Changed, context.Message.Source, context.CancellationToken);
    }
}