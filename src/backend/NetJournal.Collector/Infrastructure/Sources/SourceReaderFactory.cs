using System;
using System.Collections.Generic;
using System.Linq;
using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public class SourceReaderFactory(IEnumerable<ISourceReaderBuilder> builders) : ISourceReaderFactory
{
    public ISourceReader Create(SourceConfig source)
    {
        var builder = builders.FirstOrDefault(b => b.SourceType.Equals(source.Type, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown source type: {source.Type}");

        return builder.Build(source);
    }
}
