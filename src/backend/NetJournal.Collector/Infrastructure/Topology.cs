namespace NetJournal.Collector.Infrastructure;

public static class Topology
{
    public const string Exchange = "topic:netjournal.events";
    public const string CollectorReady = "collector.ready";
    public const string AnnotatorDone = "annotator.done";
}
