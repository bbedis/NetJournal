using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Application.Messaging;
using NetJournal.Collector.Infrastructure.Messaging;
using NSubstitute;
using Xunit;

namespace NetJournal.Collector.Unit.Tests.Messaging;

public class BusReadyConsumerTests
{
    [Fact]
    public async Task Consume_Should_Signal_The_Ready_Gate()
    {
        var gate = new BusReadyGate();
        var consumer = new BusReadyConsumer(gate, Substitute.For<ILogger<BusReadyConsumer>>());

        gate.IsReady.Should().BeFalse();

        await consumer.Consume(Substitute.For<ConsumeContext<BusReadyProbe>>());

        gate.IsReady.Should().BeTrue();
    }
}
