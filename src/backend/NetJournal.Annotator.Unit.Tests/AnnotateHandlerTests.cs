using FluentAssertions;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Repositories;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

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

        var llm = Substitute.For<IOllamaClient>();
        llm.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(expectedMetadata);

        var bus = Substitute.For<IMessageBus>();

        var handler = new AnnotateHandler(repo, llm, bus);

        var result = await handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        result.ArticleId.Should().Be(articleId);
        result.Metadata.Companies.Should().Contain("ACME Corp");
        result.Metadata.Persons.Should().Contain("John Doe");

        await repo.Received(1).GetByIdAsync(articleId, Arg.Any<CancellationToken>());
        await llm.Received(1).ExtractAsync(article.Content, Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(Arg.Is<Article>(a => a.Status == "annotated"), Arg.Any<CancellationToken>());
        await bus.Received(1).PublishAsync(
            Topology.Exchange,
            Topology.AnnotatorDone,
            Arg.Is<AnnotatorDoneMessage>(m => m.ArticleId == articleId),
            CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_ShouldThrow_NotFound_WhenArticleMissing()
    {
        var articleId = Guid.NewGuid();

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns((Article?)null);

        var llm = Substitute.For<IOllamaClient>();
        var bus = Substitute.For<IMessageBus>();

        var handler = new AnnotateHandler(repo, llm, bus);

        var act = () => handler.HandleAsync(new AnnotateCommand(articleId), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}
