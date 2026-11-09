namespace NetJournal.Collector.Application.Messaging;

// Shared, singleton liveness gate. The collector worker publishes BusReadyProbe and polls
// IsReady; the BusReadyConsumer flips it to true once the probe round-trips through RabbitMQ,
// i.e. the broker connection is established. Awaits the first collection cycle on this so
// the first batch's ArticleCollected publishes are not lost in the startup connect window.
public interface IBusReadyGate
{
    bool IsReady { get; }
    void Signal();
}

public class BusReadyGate : IBusReadyGate
{
    private readonly System.Threading.Tasks.TaskCompletionSource<bool> _ready =
        new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsReady => _ready.Task.IsCompletedSuccessfully;

    // Idempotent: the TCS only completes once, so repeated Signal() calls are safe.
    public void Signal() => _ready.TrySetResult(true);
}
