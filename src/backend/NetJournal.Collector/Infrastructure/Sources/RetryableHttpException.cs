namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Signals an HTTP response that is transient and worth a bounded retry — the typed
/// counterpart of an upstream <c>5xx</c> or a <c>429</c> whose <c>Retry-After</c> is
/// missing/unparseable (so the caller falls back to the exponential backoff in the
/// resilience pipeline). Distinct from <see cref="HttpRequestException"/>, which with
/// <c>HttpClient.SendAsync</c> covers only transport faults — <c>SendAsync</c> no longer
/// throws on a non-2xx status, so a 5xx would otherwise slip through unhandled.
/// The resilience pipeline handles this type (retryable); <see cref="HttpStatusException"/>
/// is deliberately not handled (a 4xx is permanent — retrying wastes attempts).
/// </summary>
public sealed class RetryableHttpException : Exception
{
    public RetryableHttpException(string message) : base(message) { }

    public RetryableHttpException(string message, Exception innerException) : base(message, innerException) { }
}
