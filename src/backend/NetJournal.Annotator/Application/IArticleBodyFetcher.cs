namespace NetJournal.Annotator.Application;

/// <summary>
/// Fetches an article's page and reduces its HTML to clean body text, so the LLM annotator works
/// on real content instead of a truncated feed summary. This is the ONLY place the HTTP/HTML
/// concern lives; the interface keeps that concern out of the application layer (callers depend on
/// this, never on the concrete <c>HtmlArticleBodyFetcher</c> or on HtmlAgilityPack).
/// </summary>
public interface IArticleBodyFetcher
{
    /// <summary>
    /// Returns cleaned article text for the page at <paramref name="url"/>, or an empty string when
    /// the page is fetched but carries no extractable text (a genuinely body-less link).
    /// Transient fetch failures (429 / 5xx / network / timeout) THROW, so the caller can route them
    /// to the retry path instead of marking the article terminal.
    /// </summary>
    Task<string> FetchAndCleanAsync(string url, CancellationToken ct = default);
}
