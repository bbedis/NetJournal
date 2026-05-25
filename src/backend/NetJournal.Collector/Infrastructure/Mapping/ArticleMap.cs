using Dapper;
using System.Text.Json;
using NetJournal.Collector.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Mapping;

internal static class ArticleMap
{
    public const string SqlColumns = "id, title, content, url, source_name, source_type, " +
                                     "published_at, collected_at, status, metadata, created_at, updated_at";

    public static Article MapFrom(dynamic row)
    {
        return new Article(
            Id:       Guid.Parse(row.id.ToString()),
            Title:    row.title?.ToString() ?? "",
            Content:  row.content?.ToString() ?? "",
            Url:      row.url?.ToString() ?? "",
            SourceName: row.source_name?.ToString() ?? "",
            SourceType: row.source_type?.ToString() ?? "",
            PublishedAt: TryParseDateTime(row.published_at),
            CollectedAt: DateTime.Parse(row.collected_at.ToString()),
            Status:    row.status?.ToString() ?? "pending_annotation",
            Metadata:  JsonDocument.Parse(row.metadata?.ToString() ?? "{}"),
            CreatedAt: DateTime.Parse(row.created_at.ToString()),
            UpdatedAt: DateTime.Parse(row.updated_at.ToString())
        );
    }

    private static DateTime? TryParseDateTime(dynamic value)
    {
        if (value == null || value == DBNull.Value)
            return null;
        return DateTime.Parse(value.ToString());
    }
}
