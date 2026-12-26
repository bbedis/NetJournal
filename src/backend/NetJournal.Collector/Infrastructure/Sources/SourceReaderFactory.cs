using System;
using System.Collections.Generic;
using System.Linq;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Telemetry;

namespace NetJournal.Collector.Infrastructure.Sources;

public class SourceReaderFactory(
    IEnumerable<ISourceReaderBuilder> builders,
    ILogger<LoggingSourceReader> logger,
    ITelemetryRepository telemetry) : ISourceReaderFactory
{
    public ISourceReader Create(SourceConfig source)
    {
        var builder = builders.FirstOrDefault(b => b.SourceType.Equals(source.Type, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown source type: {source.Type}");

        // Every reader is wrapped so the cycle log names each source it asked, whatever type it is.
        return new LoggingSourceReader(
            builder.Build(source), logger, telemetry, source.Type, source.Name, source.Url, source.Provider);
    }
}