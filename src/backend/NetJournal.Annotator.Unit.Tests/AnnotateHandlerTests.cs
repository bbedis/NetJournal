using FluentAssertions;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using MassTransit;

namespace NetJournal.Annotator.Unit.Tests;

public class AnnotateHandlerTests
{
    [Fact]
    public async Task HandleAsync_ShouldExtract_MetadataAndUpdate_Article()
    {
        var articleId = Guid.NewGuid();
        var article = new Article(
            Id: articleId,
            Title: "Test Article",
            Content: "Some content about ACME Corp and John Doe",
            Url: "https://example.com",
            SourceName: "Test",
            SourceType: "rss",
            PublishedAt: null,
            CollectedAt: DateTime.UtcNow,
            Status: "pending_annotation",
            Metadata: System.Text.Json.JsonDocument.Parse("{}"),
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);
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

        var llm = Substitute.For<ILlmClient>();
        llm.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(expectedMetadata);

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, llm, bus);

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
    }

    [Fact]
    public async Task HandleAsync_ShouldThrow_NotFound_WhenArticleMissing()
    {
        var articleId = Guid.NewGuid();

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns((Article?)null);

        var llm = Substitute.For<ILlmClient>();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, llm, bus);

        var act = () => handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task HandleAsync_ShouldMark_Failed_AndNotPublish_WhenLlmThrows()
    {
        var articleId = Guid.NewGuid();
        var article = new Article(
            Id: articleId,
            Title: "Test Article",
            Content: "Some content that the LLM cannot parse",
            Url: "https://example.com",
            SourceName: "Test",
            SourceType: "rss",
            PublishedAt: null,
            CollectedAt: DateTime.UtcNow,
            Status: "pending_annotation",
            Metadata: System.Text.Json.JsonDocument.Parse("{}"),
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var llm = Substitute.For<ILlmClient>();
        // LLM exhausted all retries -> LlmClient throws -> handler must mark `failed`.
        llm.When(x => x.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Throws(new LlmExtractionException("simulated LLM extraction failure"));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, llm, bus);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.IsEmpty.Should().BeTrue();

        // A failed extraction is left unindexed: status `failed`, no downstream publish.
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "failed"), Arg.Any<CancellationToken>());
        await bus.DidNotReceive()
            .Publish(Arg.Any<AnnotatorDoneMessage>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ShouldMark_Skipped_WhenContentEmpty()
    {
        var articleId = Guid.NewGuid();
        var article = new Article(
            Id: articleId,
            Title: "Scraped list link",
            Content: "   ",
            Url: "https://example.com",
            SourceName: "Test",
            SourceType: "scraper",
            PublishedAt: null,
            CollectedAt: DateTime.UtcNow,
            Status: "pending_annotation",
            Metadata: System.Text.Json.JsonDocument.Parse("{}"),
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        var llm = Substitute.For<ILlmClient>();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new AnnotateHandler(repo, llm, bus);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.IsEmpty.Should().BeTrue();

        // Body-less input is terminal: no LLM call, marked "skipped", never indexed downstream.
        await llm.DidNotReceive().ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "skipped"), Arg.Any<CancellationToken>());
        await bus.DidNotReceive()
            .Publish(Arg.Any<AnnotatorDoneMessage>(), Arg.Any<CancellationToken>());
    }
}
