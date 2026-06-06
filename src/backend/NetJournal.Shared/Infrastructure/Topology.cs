namespace NetJournal.Shared.Infrastructure;

public static class Topology
{
    // --- Exchange ---
    public const string Exchange = "topic:netjournal.events";

    // --- Queues (declared + bound by their respective consumers) ---
    public const string AnnotatorQueue = "annotator.commands";
    public const string SearcherQueue = "searcher.indexer";

    // --- Routing Keys ---
    public const string CollectorReady = "collector.ready";
    public const string AnnotatorDone = "annotator.done";
}
