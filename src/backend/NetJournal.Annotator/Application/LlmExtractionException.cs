namespace NetJournal.Annotator.Application;

/// <summary>
/// Thrown by <see cref="NetJournal.Annotator.Infrastructure.LLM.LlmClient"/> when every retry
/// attempt of an LLM extraction still failed (empty content, truncated/invalid JSON, or a
/// transport error on the endpoint). A parsed payload — even with no entities — is a terminal,
/// real result and does NOT throw. The handler turns this into a `failed` article status so the
/// retry worker can re-annotate it later, instead of silently indexing hollow metadata.
/// </summary>
public sealed class LlmExtractionException(string message) : Exception(message);
