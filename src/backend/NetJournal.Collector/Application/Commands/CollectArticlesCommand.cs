using NetJournal.Shared;

namespace NetJournal.Collector.Application.Commands;

public record CollectArticlesCommand(int MaxArticles = 2000) : ICommand<CollectResult>;
public record CollectResult(int Retrieved, int New);
