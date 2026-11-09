using System;
using FluentAssertions;
using NetJournal.Collector.Worker;
using Xunit;

namespace NetJournal.Collector.Unit.Tests.Worker;

// TDD for the 10-minute E2E scheduling (task 0): the collector must be able to run on a
// sub-hour cadence via Collector:PollingIntervalMinutes, which takes precedence over the
// legacy Collector:PollingIntervalHours. A fractional hour cannot be expressed through the
// int-valued hours key (GetValue<int> rounds "0.16" to 0 -> no-delay hot spin), so the
// minutes key is the only safe way to request 10 minutes.
public class CollectWorkerTests
{
    [Fact]
    public void ResolveInterval_PollingIntervalMinutes_Wins_Over_Hours()
    {
        // 10 minutes must win even when a 6h default is present.
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 10, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void ResolveInterval_Zero_Minutes_Falls_Back_To_Hours()
    {
        // Minutes unset (0) preserves production behaviour: the 6h hours default is used.
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 0, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromHours(6));
    }

    [Fact]
    public void ResolveInterval_E2E_Ten_Minutes_Cadence_Is_Ten_Minutes()
    {
        // The exact value the E2E compose sets (COLLECTOR__POLLINGINTERVALMINUTES=10).
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 10, pollingIntervalHours: 0);

        interval.Should().Be(TimeSpan.FromMinutes(10));
        interval.Should().BeLessThan(TimeSpan.FromHours(1));
    }

    [Fact]
    public void ResolveInterval_Zero_Both_Returns_Hours_Default()
    {
        // No override at all -> the hours value is honored (here 6h default).
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 0, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromHours(6));
    }
}
