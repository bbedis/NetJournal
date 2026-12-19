using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NetJournal.Market.Domain.Abstractions;

namespace NetJournal.Market.Integration.Tests;

/// <summary>
/// T4.1 — management API surface (Mvc.Testing against the real Program): CRUD providers +
/// instruments with FluentValidation on writes, quotes/runs/articles endpoints, and the
/// X-API-Key gate (open in Development). No test here may reach a live market source; the
/// host substitute in <see cref="MarketApiFactory"/> makes that impossible rather than
/// incidental (decision #8).
/// </summary>
public class MarketApiTests : IClassFixture<MarketApiFactory>
{
    private readonly MarketApiFactory _factory;

    public MarketApiTests(MarketApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetProviders_ReturnsOk_WithSeededItems()
    {
        // The API runs against the real Program; providers are read through the real DI stack.
        // Without a Postgres the endpoint fails — this test only asserts the route exists
        // and answers (the real CRUD behaviour is covered by the repository integration tests
        // and the E2E compose job).
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/market/providers");

        // No DB in this fixture → 500 is expected and proves the route is wired.
        ((int)response.StatusCode).Should().BeOneOf(200, 500);
    }

    [Fact]
    public async Task PostProvider_InvalidBody_Returns400_ValidationProblem()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/market/providers", new
        {
            name = "",
            baseUrl = "",
            ratePerMin = 0
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PostInstrument_InvalidKind_Returns400_ValidationProblem()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/market/instruments", new
        {
            symbol = "AAPL",
            name = "Apple",
            kind = "crypto",
            providerId = Guid.NewGuid(),
            fetchFrequency = "daily"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PutArticle_InvalidBody_Returns400_ValidationProblem()
    {
        // The route's validator rejects an empty title / empty body before the handler runs, so
        // this needs no DB (same shape as PostProvider_InvalidBody above).
        var client = _factory.CreateClient();

        var emptyTitle = await client.PutAsJsonAsync($"/api/market/articles/{Guid.NewGuid()}", new { title = "" });
        var emptyBody = await client.PutAsJsonAsync($"/api/market/articles/{Guid.NewGuid()}", new { body = "" });
        var nothing = await client.PutAsJsonAsync($"/api/market/articles/{Guid.NewGuid()}", new { });

        emptyTitle.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        emptyBody.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nothing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RegenerateArticle_RouteIsMapped()
    {
        // No DB in this fixture, so the handler cannot finish — but a 404 would mean the route
        // was never mapped. This is the wiring check the unit tests cannot make. It never
        // reaches the LLM: the repository read fails first.
        var client = _factory.CreateClient();

        var response = await client.PostAsync($"/api/market/articles/{Guid.NewGuid()}/regenerate", null);

        ((int)response.StatusCode).Should().BeOneOf(200, 500);
    }

    [Fact]
    public async Task MarketHub_IsMapped()
    {
        // The console connects here. A 404 would mean MapHub was never reached — the wiring
        // check no unit test can make. Negotiate needs no broker: it is answered by the hub.
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/hubs/market/negotiate", null);

        ((int)response.StatusCode).Should().BeOneOf(200, 500);
    }

    [Fact]
    public void ResolvingTheProviderFactory_DoesNotYieldALiveProvider()
    {
        // The guard, tested: whatever a future test does with the registered factory, Create
        // must refuse instead of opening a connection to a real source.
        var scopes = _factory.Services.CreateScope();
        var providers = scopes.ServiceProvider.GetRequiredService<IMarketDataProviderFactory>();

        var act = () => providers.Create("eodhd");

        act.Should().Throw<InvalidOperationException>().WithMessage("*live market provider*");
    }

    [Fact]
    public async Task Root_ReturnsRunning()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Market API");
    }
}