namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// LLM-written article row (market_article): one topic produces one row PER LANGUAGE sharing
/// <see cref="TopicKey"/> ("{symbol}:{quote_date}"); UNIQUE(topic_key, language) makes
/// regeneration idempotent. <see cref="Instruments"/> / <see cref="NewsRefs"/> are the JSONB
/// provenance so every figure traces to input rows. Nothing publishes automatically — admin
/// review flips status draft → published/rejected.
/// </summary>
public record MarketArticle(
    Guid Id,
    string TopicKey,
    string Language,
    string Title,
    string Body,
    string Status,
    string Model,
    string Instruments,
    string NewsRefs,
    DateTime? PublishedAt = null,
    // Set while an async rewrite is running, null when the row is idle. The console reads it to
    // show a spinner that survives a reload.
    DateTime? RegeneratingAt = null);