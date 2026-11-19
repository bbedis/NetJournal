using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace NetJournal.Collector.Unit.Tests.Infrastructure;

// Tests-only fixed-response handler: enqueues predefined responses and CAPTURES every request
// sent, so conditional validators (If-None-Match / If-Modified-Since) can be asserted on the
// actual request. A fresh request must be built per attempt (an HttpRequestMessage may only be
// sent once), which the fetcher now does inside its retry pipeline — so each retry enqueues its
// own response here. Precedent: Annotator's HtmlArticleBodyFetcher StubHandler.
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _responses;
    private HttpResponseMessage? _loop; // when set, served on every call (models a status that holds across retries)

    public List<HttpRequestMessage> Requests { get; } = new();

    public FakeHttpHandler(params HttpResponseMessage[] responses)
    {
        _responses = new Queue<HttpResponseMessage>(responses);
    }

    // A handler that serves the same response on every call — a 503 that stays 503 or a 429 that
    // stays 429 across the pipeline's retries, without enqueuing N copies.
    public static FakeHttpHandler Looping(HttpResponseMessage response)
    {
        var handler = new FakeHttpHandler();
        handler._loop = response;
        return handler;
    }

    public void Enqueue(HttpResponseMessage response) => _responses.Enqueue(response);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        if (_responses.Count > 0)
            return Task.FromResult(_responses.Dequeue());
        if (_loop is not null)
            return Task.FromResult(_loop);
        throw new InvalidOperationException("FakeHttpHandler has no response to serve.");
    }

    // ── Response builders ──────────────────────────────────────────────────────────

    public static HttpResponseMessage Ok(string body, string? etag = null, DateTimeOffset? lastModified = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body))
        };
        if (etag is not null)
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        if (lastModified is { } lm)
            // Last-Modified is not a typed property on HttpResponseHeaders in .NET; add it raw and
            // the fetcher reads it back via TryGetValues.
            response.Headers.TryAddWithoutValidation("Last-Modified", lm.ToString("R"));
        return response;
    }

    public static HttpResponseMessage OkBytes(byte[] bytes)
        => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    public static HttpResponseMessage NotModified() => new(HttpStatusCode.NotModified);

    public static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    // 429 with an optional Retry-After. Null => header absent; "garbage" => present but
    // unparseable (the fetcher must fall back to the exponential backoff, not persist a cooldown).
    public static HttpResponseMessage RateLimited(string? retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }
}
