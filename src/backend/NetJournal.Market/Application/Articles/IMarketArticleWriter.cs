namespace NetJournal.Market.Application.Articles;

/// <summary>
/// The LLM boundary for article writing (rule I1: the OpenAI SDK stays inside
/// Infrastructure/Llm, handlers depend on this interface only). Deliberately text-in /
/// text-out — unlike the Annotator's <c>ILlmClient</c>, which parses an entity JSON
/// document and is therefore not reusable here.
/// </summary>
public interface IMarketArticleWriter
{
    /// <summary>Model name recorded on the article row, so every draft is traceable.</summary>
    string Model { get; }

    /// <summary>
    /// One writing pass for a single (topic, language) pair. Returns the full article text.
    /// Throws when every attempt produced no usable output — a silent empty article would be
    /// worse than a failed run.
    /// </summary>
    Task<string> WriteAsync(string prompt, CancellationToken ct = default);
}