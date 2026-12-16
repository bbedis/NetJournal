using System.Net;
using System.Text;

namespace NetJournal.Market.Unit.Tests.Infrastructure;

// Tests-only fixed-response handler: enqueues predefined responses and captures every request
// sent, so provider wrappers can be asserted on the actual URL, headers and payload without
// any live network call. Same pattern as the Collector's FakeHttpHandler.
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _responses = new();
    private HttpResponseMessage? _loop; // when set, served on every call

    public List<HttpRequestMessage> Requests { get; } = new();

    public FakeHttpHandler(params HttpResponseMessage[] responses)
    {
        foreach (var response in responses)
            _responses.Enqueue(response);
    }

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

    public static HttpResponseMessage Ok(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    // 429 with an optional Retry-After. Null => header absent.
    public static HttpResponseMessage RateLimited(string? retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }
}