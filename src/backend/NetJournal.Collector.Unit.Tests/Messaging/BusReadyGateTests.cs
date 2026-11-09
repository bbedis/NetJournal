using FluentAssertions;
using NetJournal.Collector.Application.Messaging;
using Xunit;

namespace NetJournal.Collector.Unit.Tests.Messaging;

public class BusReadyGateTests
{
    [Fact]
    public void IsReady_Should_BeFalse_Before_Signal()
    {
        var gate = new BusReadyGate();

        gate.IsReady.Should().BeFalse();
    }

    [Fact]
    public void Signal_Should_Make_IsReady_True()
    {
        var gate = new BusReadyGate();
        gate.Signal();

        gate.IsReady.Should().BeTrue();
    }

    [Fact]
    public void Signal_Should_Be_Idempotent()
    {
        var gate = new BusReadyGate();
        gate.Signal();
        gate.Signal();

        gate.IsReady.Should().BeTrue();
    }
}
