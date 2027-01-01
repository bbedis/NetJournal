using Microsoft.AspNetCore.SignalR;

namespace NetJournal.Search.Infrastructure.Messaging;

/// <summary>
/// The app's live news channel — the news-side twin of <c>MarketHub</c>. No hub methods: the
/// server only ever pushes, and it pushes one thing — "a collector batch is fully treated".
/// SignalR itself is confined to this file and its consumer; nothing in the application layer
/// names it. The path does not start with /api, so the API-key middleware does not gate it.
/// </summary>
public class NewsHub : Hub
{
    /// <summary>
    /// Client event name. The app listens for this exact string. Payload is one object with
    /// fixed lowercase keys — <c>batchId</c> (string) and <c>count</c> (int): the instance
    /// SendAsync overload takes a single data argument, and a dictionary's keys survive any
    /// serializer naming policy, unlike an object's property names.
    /// </summary>
    public const string ArticlesNew = "articles:new";
}