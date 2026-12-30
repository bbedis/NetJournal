using NetJournal.Shared;

namespace NetJournal.Market.Application.Commands;

/// <summary>
/// One article-dispatch pass (run mode `articles`, daily CronJob). <paramref name="TargetDate"/>
/// pins the quote date to write about; null (the CronJob default) means "the newest quote
/// date we hold" — the only date a fresh collection can speak about.
/// <para>
/// The pass is a PRODUCER: it selects candidates and publishes one
/// <see cref="Domain.Messages.MarketArticleRequested"/> per (topic, language), then exits. The
/// LLM work happens in the article consumers, so this never holds a model call open.
/// </para>
/// </summary>
public record GenerateMarketArticlesCommand(DateOnly? TargetDate = null) : ICommand<GenerateMarketArticlesResult>;

/// <summary>
/// What one pass handed to the queue, not what was written: the pass publishes and exits, and the
/// article consumers do the LLM work afterwards. <paramref name="Skipped"/> counts candidates
/// dropped for lacking a collected article to explain the move.
/// </summary>
public record GenerateMarketArticlesResult(int Candidates, int Queued, int Skipped);