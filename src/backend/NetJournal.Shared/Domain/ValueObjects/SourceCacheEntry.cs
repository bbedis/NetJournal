namespace NetJournal.Shared.Domain.ValueObjects;

/// <summary>
/// Mutable per-source collection state, persisted in the <c>source_cache</c> table and shared
/// across collector replicas:
/// <see cref="ETag"/> / <see cref="LastModified"/> are the last HTTP validators seen (sent back
/// as <c>If-None-Match</c> / <c>If-Modified-Since</c> on the next poll; a <c>304</c> means
/// "unchanged" — no download, no annotation); <see cref="NextAttemptAtUtc"/> is the 429 cooldown
/// (until-when the source must not be polled; null = eligible now).
///
/// <see cref="LastWrittenAtUtc"/> is **last write, not last success**: a 304, a 429 and a 200 all
/// bump it, because it is the row's own update stamp. Read it as "this source was looked at", never
/// as "this source gave us articles" — an operator who reads a 304 as a success will believe a
/// feed that has been unchanged for a week is still being harvested.
/// </summary>
public record SourceCacheEntry(
    string SourceUrl,
    string? ETag,
    DateTime? LastModified,
    DateTime? NextAttemptAtUtc,
    DateTime? LastWrittenAtUtc = null);
