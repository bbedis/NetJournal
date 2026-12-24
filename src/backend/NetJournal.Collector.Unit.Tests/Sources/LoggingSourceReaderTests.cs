using FluentAssertions;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared.Domain.Entities;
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

    [Fact]
    public async Task FetchAsync_ShouldLogTheSourceAndTheCountItReturned()
    {
        var logger = new CapturingLogger();
        var reader = new LoggingSourceReader(
            ReaderReturning(a(), b()), logger, "rss", "Le Monde Économie", "https://example.com/feed");

        var articles = await reader.FetchAsync(3);

        articles.Should().HaveCount(2);
        logger.Infos.Should().Contain(i =>
            i.Contains("Le Monde Économie") && i.Contains("2") && i.Contains("cap 3"));
    }

    // Several rows share a provider and some carry no name, so the URL is the fallback identity.
    [Fact]
    public async Task FetchAsync_WhenTheSourceHasNoName_ShouldLogTheUrl()
    {
        var logger = new CapturingLogger();
        var reader = new LoggingSourceReader(
            ReaderReturning(), logger, "news", null, "https://api.example.com/news");

        await reader.FetchAsync(5);

        logger.Infos.Should().Contain(i => i.Contains("https://api.example.com/news"));
    }

    private static Article a() => Article.New("A", "C", "https://example.com/1", "RSS", "rss");

    private static Article b() => Article.New("B", "C", "https://example.com/2", "RSS", "rss");
}