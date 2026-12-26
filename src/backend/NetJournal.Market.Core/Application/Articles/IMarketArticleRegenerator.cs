using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Application.Articles;

/// <summary>
/// The rewrite boundary (same shape as <see cref="IMarketArticleWriter"/>): the command handler
/// queues, the implementation runs. Keeping it behind an interface is what lets the handler be
/// tested without waiting on a real LLM pass.
/// </summary>
public interface IMarketArticleRegenerator
{
    /// <summary>Queue a rewrite and return immediately. Never throws.</summary>
    void Start(MarketArticle article);
}