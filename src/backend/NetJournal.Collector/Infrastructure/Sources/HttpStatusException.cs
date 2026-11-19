namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Signals a permanent client-error status (<c>400..499</c>, other than the <c>429</c>
/// which gets its own cooldown treatment). It is deliberately NOT handled by the
/// resilience pipeline: retrying a 400/404/500-style client error fails identically
/// every attempt, so the source is isolated after a single try instead of burning the
/// retry budget.
/// </summary>
public sealed class HttpStatusException : Exception
{
    public int StatusCode { get; }

    public HttpStatusException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}
