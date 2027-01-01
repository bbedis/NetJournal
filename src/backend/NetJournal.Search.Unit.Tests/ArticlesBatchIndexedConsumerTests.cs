using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Search.Infrastructure.Messaging;
using NetJournal.Shared.Domain.Entities;
using NSubstitute;

namespace NetJournal.Search.Unit.Tests;

public class ArticlesBatchIndexedConsumerTests
{
    private static ConsumeContext<ArticlesBatchIndexed> BatchMessage(Guid batchId, int total)
    {
        var context = Substitute.For<ConsumeContext<ArticlesBatchIndexed>>();
        context.Message.Returns(new ArticlesBatchIndexed(batchId, total));
        context.CancellationToken.Returns(CancellationToken.None);
        return context;
    }

    [Fact]
    public async Task Consume_ShouldPushTheBatchIdAndTheTreatedCount()
    {
        var batchId = Guid.NewGuid();
        var hub = Substitute.For<IHubContext<NewsHub>>();
        var clients = Substitute.For<IHubClients>();
        hub.Clients.Returns(clients);
        var all = Substitute.For<IClientProxy>();
        clients.All.Returns(all);

        var consumer = new ArticlesBatchIndexedConsumer(
            hub, NullLogger<ArticlesBatchIndexedConsumer>.Instance);

        await consumer.Consume(BatchMessage(batchId, 11));

        // SendAsync is a ClientProxyExtensions extension forwarding to IClientProxy's single
        // member SendCoreAsync(method, object[] args, ct) — asserted here, not through the
        // extension: matchers registered on an extension call bind against the forwarding
        // signature and blow up as RedundantArgumentMatcherException.
        await all.Received(1).SendCoreAsync(
            NewsHub.ArticlesNew,
            Arg.Is<object[]>(args =>
                args.Length == 1
                && args[0].GetType() == typeof(Dictionary<string, object>)
                && (string)((Dictionary<string, object>)args[0])["batchId"] == batchId.ToString()
                && (int)((Dictionary<string, object>)args[0])["count"] == 11),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_ShouldLetABrokerFailureEscapeSoTheBrokerSeesIt()
    {
        // The consumer does not catch — same shape as MarketChangedConsumer: MassTransit sees
        // the failure, retries, then parks the message. This test pins that the exception
        // escapes Consume rather than being silently eaten.
        var hub = Substitute.For<IHubContext<NewsHub>>();
        var clients = Substitute.For<IHubClients>();
        hub.Clients.Returns(clients);
        var all = Substitute.For<IClientProxy>();
        clients.All.Returns(all);
        all.SendCoreAsync(Arg.Any<string>(), Arg.Any<object[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("socket gone")));

        var consumer = new ArticlesBatchIndexedConsumer(
            hub, NullLogger<ArticlesBatchIndexedConsumer>.Instance);

        var act = () => consumer.Consume(BatchMessage(Guid.NewGuid(), 3));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}