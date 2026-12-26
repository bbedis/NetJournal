using FluentAssertions;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Telemetry;
using NSubstitute;

namespace NetJournal.Collector.Unit.Tests.Sources;

// The cycle log is the only per-source view of a collection run, so it is asserted rather than
// assumed: every source must be named, with the count it returned and the cap it was asked for.
public class LoggingSourceReaderTests
{
    private sealed class CapturingLogger : ILogger<LoggingSourceReader>
    {
        public List<string> Infos { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Information)
                Infos.Add(formatter(state, exception));
        }
    }

    private static ISourceReader ReaderReturning(params Article[] articles)
    {
        var reader = Substitute.For<ISourceReader>();
        reader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)articles);
        return reader;
    }

    // Records what the decorator measured, so the timing assertions read the event itself rather
    // than a wall clock — a duration is asserted only to be non-negative and present.
    private static (ITelemetryRepository Telemetry, List<TelemetryEvent> Recorded) CapturingTelemetry()
    {
        var recorded = new List<TelemetryEvent>();
        var telemetry = Substitute.For<ITelemetryRepository>();
        telemetry.When(t => t.RecordAsync(Arg.Any<TelemetryEvent>(), Arg.Any<CancellationToken>()))
            .Do(call => recorded.Add(call.Arg<TelemetryEvent>()));
        return (telemetry, recorded);
    }

    [Fact]
    public async Task FetchAsync_ShouldLogTheSourceAndTheCountItReturned()
    {
        var logger = new CapturingLogger();
        var (telemetry, recorded) = CapturingTelemetry();
        var reader = new LoggingSourceReader(
            ReaderReturning(a(), b()), logger, telemetry, "rss", "Le Monde Économie",
            "https://example.com/feed");

        var articles = await reader.FetchAsync(3);

        articles.Should().HaveCount(2);
        logger.Infos.Should().Contain(i =>
            i.Contains("Le Monde Économie") && i.Contains("2") && i.Contains("cap 3"));
        recorded.Should().Contain(e =>
            e.Kind == "source" && e.Name == "Le Monde Économie" && e.Success
            && e.SourceType == "rss" && e.DurationMs >= 0);
    }

    // Several rows share a provider and some carry no name, so the URL is the fallback identity.
    [Fact]
    public async Task FetchAsync_WhenTheSourceHasNoName_ShouldLogTheUrl()
    {
        var logger = new CapturingLogger();
        var (telemetry, _) = CapturingTelemetry();
        var reader = new LoggingSourceReader(
            ReaderReturning(), logger, telemetry, "news", null, "https://api.example.com/news");

        await reader.FetchAsync(5);

        logger.Infos.Should().Contain(i => i.Contains("https://api.example.com/news"));
    }

    // A failing source is the case the dashboard exists for, so the failure must be recorded AND
    // rethrown: swallowing it would turn an isolated per-source failure into a quiet success.
    [Fact]
    public async Task FetchAsync_WhenTheSourceFails_ShouldRecordTheFailure_AndReThrow()
    {
        var logger = new CapturingLogger();
        var (telemetry, recorded) = CapturingTelemetry();
        var failing = Substitute.For<ISourceReader>();
        failing.When(r => r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new HttpRequestException("status code does not indicate success: 429"));
        var reader = new LoggingSourceReader(
            failing, logger, telemetry, "news", "CurrentsAPI — Finance",
            "https://api.currentsapi.services/v1/latest-news", provider: "currentsapi");

        var act = () => reader.FetchAsync(5);

        await act.Should().ThrowAsync<HttpRequestException>();
        recorded.Should().ContainSingle(e =>
            !e.Success && e.Error == nameof(HttpRequestException)
            && e.Provider == "currentsapi" && e.Name == "CurrentsAPI — Finance");
    }

    private static Article a() => Article.New("A", "C", "https://example.com/1", "RSS", "rss");

    private static Article b() => Article.New("B", "C", "https://example.com/2", "RSS", "rss");
}