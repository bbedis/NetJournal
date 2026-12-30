namespace NetJournal.Market.Domain.Messages;

/// <summary>
/// "Write this article" — the unit of work for the article consumers, one message per
/// (topic, language), which is exactly one LLM pass and one row. <see cref="TopicKey"/> is
/// "{symbol}:{yyyy-MM-dd}", the same key the daily pass writes, so the consumer needs nothing
/// beyond this record plus the repositories to rebuild its context.
/// <para>
/// <see cref="ArticleId"/> is null for a fresh draft (the scheduled pass) and set when the admin
/// console asked for an existing draft to be rewritten. Both land on the same consumers because
/// the work is identical — build the context, one LLM pass — and only the sink differs.
/// </para>
/// <para>
/// Deliberately carries no entities: like <see cref="MarketChangedMessage"/>, the payload holds
/// only identifiers, so nothing sensitive can leak through a push and the consumer re-reads
/// whatever it needs from the repositories.
/// </para>
/// </summary>
public record MarketArticleRequested(string TopicKey, string Language, Guid? ArticleId = null);