using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Shared.Domain.Entities;
using NSubstitute;

namespace NetJournal.Annotator.Unit.Tests;

public class OllamaClientTests
{
    [Fact]
    public async Task ExtractAsync_ShouldReturnEmpty_WhenContentIsEmpty()
    {
        var config = new Dictionary<string, string?> { ["Ollama:Model"] = "test" };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(config)
            .Build();
        var client = new OllamaClient(Substitute.For<IHttpClientFactory>(), configuration);

        var result = await client.ExtractAsync("", CancellationToken.None);

        result.Should().NotBeNull();
        result!.Companies.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractAsync_ShouldReturnEmpty_WhenContentIsNull()
    {
        var config = new Dictionary<string, string?> { ["Ollama:Model"] = "test" };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(config)
            .Build();
        var client = new OllamaClient(Substitute.For<IHttpClientFactory>(), configuration);

        var result = await client.ExtractAsync(null!, CancellationToken.None);

        result.Should().NotBeNull();
        result!.Companies.Should().BeEmpty();
    }
}
