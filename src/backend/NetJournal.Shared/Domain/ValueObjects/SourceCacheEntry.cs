namespace NetJournal.Shared.Domain.ValueObjects;

/// <summary>
/// Mutable per-source collection state, persisted in the <c>source_cache</c> table and shared
/// across collector replicas:
/// <see cref="ETag"/> / <see cref="LastModified"/> are the last HTTP validators seen (sent back
/// as <c>If-None-Match</c> / <c>If-Modified-Since</c> on the next poll; a <c>304</c> means
/// "unchanged" — no download, no annotation); <see cref="NextAttemptAtUtc"/> is the 429 cooldown
/// (until-when the source must not be polled; null = eligible now).
/// </summary>
public record SourceCacheEntry(
    string SourceUrl,
    string? ETag,
    DateTime? LastModified,
    DateTime? NextAttemptAtUtc);
