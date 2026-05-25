using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetJournal.Collector.Domain.Entities;

public record Article(
    Guid Id,
    string Title,
    string Content,
    string Url,
    string SourceName,
    string SourceType,
    DateTime? PublishedAt,
    DateTime CollectedAt,
    string Status,
    JsonDocument Metadata,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static Article New(string title, string content, string url, string sourceName, string sourceType, DateTime? publishedAt = null)
    {
        return new Article(
            Id: Guid.NewGuid(),
            Title: title,
            Content: content,
            Url: url,
            SourceName: sourceName,
            SourceType: sourceType,
            PublishedAt: publishedAt,
            CollectedAt: DateTime.UtcNow,
            Status: "pending_annotation",
            Metadata: JsonDocument.Parse("{}"),
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);
    }

    public string UrlHash => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Url)));
}
