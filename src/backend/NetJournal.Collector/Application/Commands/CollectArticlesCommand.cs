using NetJournal.Shared;

namespace NetJournal.Collector.Application.Commands;

// MaxArticles is now a PER-SOURCE cap (decision 7): the handler passes it to every reader
// unchanged instead of decrementing a shared budget, so one source's volume can never starve
// another. The cycle total is therefore no longer bounded to MaxArticles across sources.
// MaxParallelSources is the bounded fan-out degree (default 2): at most this many sources fetch
// concurrently, each running its own fetch -> insert -> publish pipeline.
public record CollectArticlesCommand(int MaxArticles = 2000, int MaxParallelSources = 2) : ICommand<CollectResult>;
public record CollectResult(int Retrieved, int New);
