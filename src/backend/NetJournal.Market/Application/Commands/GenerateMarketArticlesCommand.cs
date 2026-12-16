using NetJournal.Shared;

namespace NetJournal.Market.Application.Commands;

/// <summary>
/// One article-writing pass (run mode `articles`, daily CronJob). <paramref name="TargetDate"/>
/// pins the quote date to write about; null (the CronJob default) means "the newest quote
/// date we hold" — the only date a fresh collection can speak about.
/// </summary>
public record GenerateMarketArticlesCommand(DateOnly? TargetDate = null) : ICommand<GenerateMarketArticlesResult>;

/// <summary>
/// <paramref name="UnverifiedFigures"/> counts articles the post-generation numeric check
/// could not fully trace back to the supplied context — a review aid for the admin app, not
/// a guarantee (spec §6).
/// </summary>
public record GenerateMarketArticlesResult(int Candidates, int ArticlesWritten, int UnverifiedFigures);