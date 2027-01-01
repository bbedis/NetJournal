using System.Net.Http;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Annotator.Unit.Tests;

public class AnnotateHandlerTests
{
    private static Article MakeArticle(string content) => new(
        Id: Guid.NewGuid(),
        Title: "Test Article",
        Content: content,
        Url: "https://example.com/article",
        SourceName: "Test",
        SourceType: "rss",
        PublishedAt: null,
        CollectedAt: DateTime.UtcNow,
        Status: "pending_annotation",
        Metadata: System.Text.Json.JsonDocument.Parse("{}"),
        CreatedAt: DateTime.UtcNow,
        UpdatedAt: DateTime.UtcNow);

    // ── content already present: no fetch, straight to LLM ─────────────────────────

    [Fact]
    public async Task HandleAsync_ShouldExtract_MetadataAndUpdate_Article()
    {
        var article = MakeArticle("Some content about ACME Corp and John Doe in France");
        var articleId = article.Id;

        var expectedMetadata = new EntityMetadata(
            companies: ["ACME Corp"],
            persons: ["John Doe"],
            countries: ["France"],
            cities: ["Paris"],
            events: [],
            eventDate: null,
            tags: ["business", "france"]);

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();

        var llm = Substitute.For<ILlmClient>();
        llm.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(expectedMetadata);

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.Companies.Should().Contain("ACME Corp");
        result.Metadata.Persons.Should().Contain("John Doe");

        await repo.Received(1).GetByIdAsync(articleId, Arg.Any<CancellationToken>());
        await llm.Received(1).ExtractAsync(article.Content, Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(Arg.Is<Article>(a => a.Status == "annotated"), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(
            Arg.Is<AnnotatorDoneMessage>(m => m.ArticleId == articleId),
            Arg.Any<CancellationToken>());

        // Gate: full content must NOT trigger a body fetch.
        await fetcher.DidNotReceive().FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ── missing article ───────────────────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_ShouldThrow_NotFound_WhenArticleMissing()
    {
        var articleId = Guid.NewGuid();

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns((Article?)null);

        var fetcher = Substitute.For<IArticleBodyFetcher>();
        var llm = Substitute.For<ILlmClient>();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var act = () => handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    // ── LLM failure: content present, extraction throws ────────────────────────────

    [Fact]
    public async Task HandleAsync_ShouldMark_Failed_AndNotPublish_WhenLlmThrows()
    {
        var article = MakeArticle("Some content that the LLM cannot parse");
        var articleId = article.Id;

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();

        var llm = Substitute.For<ILlmClient>();
        llm.When(x => x.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Throws(new LlmExtractionException("simulated LLM extraction failure"));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.IsEmpty.Should().BeTrue();

        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "failed"), Arg.Any<CancellationToken>());
        await bus.DidNotReceive()
            .Publish(Arg.Any<AnnotatorDoneMessage>(), Arg.Any<CancellationToken>());
        await fetcher.DidNotReceive().FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ── empty content, but a real body is fetchable: fetch → annotate ──────────────

    [Fact]
    public async Task HandleAsync_ShouldFetchBody_ThenAnnotate_WhenContentEmpty()
    {
        const string fetchedBody = "Full text: ACME Corp expanded in Paris, France on 2026-01-15.";
        var article = MakeArticle("");   // summary-less / scraper link
        var articleId = article.Id;

        var expectedMetadata = new EntityMetadata(
            companies: ["ACME Corp"],
            persons: [],
            countries: ["France"],
            cities: ["Paris"],
            events: ["Expansion"],
            eventDate: "2026-01-15",
            tags: ["business"]);

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();
        fetcher.FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(fetchedBody);

        var llm = Substitute.For<ILlmClient>();
        llm.ExtractAsync(fetchedBody, Arg.Any<CancellationToken>()).Returns(expectedMetadata);

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.Countries.Should().Contain("France");

        // The LLM must see the FETCHED body, not the empty feed content.
        await fetcher.Received(1).FetchAndCleanAsync(article.Url, Arg.Any<CancellationToken>());
        await llm.Received(1).ExtractAsync(fetchedBody, Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "annotated"), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(
            Arg.Is<AnnotatorDoneMessage>(m => m.ArticleId == articleId),
            Arg.Any<CancellationToken>());
    }

    // ── empty content and the fetch yields nothing: terminal skip ──────────────────

    [Fact]
    public async Task HandleAsync_ShouldMark_Skipped_WhenBodyEmpty()
    {
        var article = MakeArticle("   ");   // empty feed content
        var articleId = article.Id;

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();
        fetcher.FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("");

        var llm = Substitute.For<ILlmClient>();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.IsEmpty.Should().BeTrue();

        // Fetched but empty is terminal: body was attempted, yet no LLM call, no downstream index.
        await fetcher.Received(1).FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await llm.DidNotReceive().ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "skipped"), Arg.Any<CancellationToken>());
        await bus.DidNotReceive()
            .Publish(Arg.Any<AnnotatorDoneMessage>(), Arg.Any<CancellationToken>());
    }

    // ── empty content and the fetch throws (transient): retryable failed ───────────

    [Fact]
    public async Task HandleAsync_ShouldMark_Failed_WhenBodyFetchThrows()
    {
        var article = MakeArticle("");
        var articleId = article.Id;

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();
        fetcher.When(x => x.FetchAndCleanAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Throws(new HttpRequestException("simulated upstream 503"));

        var llm = Substitute.For<ILlmClient>();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.IsEmpty.Should().BeTrue();

        // Transient fetch failure is retryable, like a failed LLM extraction: no index downstream.
        await llm.DidNotReceive().ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "failed"), Arg.Any<CancellationToken>());
        await bus.DidNotReceive()
            .Publish(Arg.Any<AnnotatorDoneMessage>(), Arg.Any<CancellationToken>());
    }

    // ── Batch completion (2026-12-31): a terminal outcome may be the batch's last ─────

    [Fact]
    public async Task HandleAsync_ShouldAnnounceTheBatch_WhenAFailedRowCompletesIt()
    {
        // The row fails annotation — terminal, never indexed — so when it is the batch's last
        // in-flight row, THIS is where the completion is observed and announced.
        var batchId = Guid.NewGuid();
        var article = MakeArticle("Some content that the LLM cannot parse") with { BatchId = batchId };
        var articleId = article.Id;

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);
        repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 10));

        var fetcher = Substitute.For<IArticleBodyFetcher>();

        var llm = Substitute.For<ILlmClient>();
        llm.When(x => x.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Throws(new LlmExtractionException("simulated LLM extraction failure"));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        await bus.Received(1).Publish(
            Arg.Is<ArticlesBatchIndexed>(m => m.BatchId == batchId && m.TotalCount == 10),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ShouldNotRunTheBatchCheck_OnTheSuccessPath()
    {
        // Success publishes AnnotatorDoneMessage and leaves the row `annotated`: the Indexer
        // observes that row's completion, not the Annotator. Pinned so the check is not
        // duplicated on the path that already has a downstream firing point.
        var article = MakeArticle("Some content about ACME Corp and John Doe in France");
        var articleId = article.Id;

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var fetcher = Substitute.For<IArticleBodyFetcher>();

        var llm = Substitute.For<ILlmClient>();
        llm.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EntityMetadata(companies: ["ACME Corp"], persons: ["John Doe"],
                countries: ["France"], cities: [], events: [], eventDate: null, tags: []));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, fetcher, llm, bus, NullLogger<AnnotateHandler>.Instance);

        await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        await repo.DidNotReceive().CountBatchAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }
}
