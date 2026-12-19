using Microsoft.AspNetCore.SignalR;

namespace NetJournal.Market.Infrastructure.Messaging;

/// <summary>
/// The admin console's live channel. No hub methods: the server only ever pushes, and it pushes
/// one thing — "reload what you are showing". SignalR itself is confined to this file and its
/// consumer; nothing in the application layer names it.
/// </summary>
public class MarketHub : Hub
{
    /// <summary>Client event name. The console listens for this exact string.</summary>
    public const string Changed = "market:changed";
}