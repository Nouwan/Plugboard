namespace Plugboard.Events;

/// <summary>Publishes events from code that has no entity to publish them on.</summary>
public sealed class EventPublisher
{
    private readonly EventChannel _channel;
    private readonly Func<IEventStoreContext> _createContext;
    private readonly TimeProvider _time;

    internal EventPublisher(EventChannel channel, Func<IEventStoreContext> createContext, TimeProvider time)
    {
        _channel = channel;
        _createContext = createContext;
        _time = time;
    }

    private async Task StoreAsync(QueuedEvent[] stored, DateTimeOffset now, CancellationToken ct)
    {
        _channel.ClaimWhatFits(stored, now);
        await using IEventStoreContext context = _createContext();
        context.EventQueue.AddRange(stored);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Hands <paramref name="integrationEvent"/> to its subscriptions. For durable subscriptions it is stored first, in
    /// a transaction of its own; when that fails this throws and nothing is handed over.
    /// </summary>
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken ct)
    {
        var envelope = EventEnvelope.Create(integrationEvent);
        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<QueuedEvent> queuedEvents = _channel.CreateQueuedEvents(envelope, now);
        QueuedEvent[] stored = queuedEvents.Where(queuedEvent => _channel.IsDurable(queuedEvent)).ToArray();

        if (stored.Length > 0)
        {
            await StoreAsync(stored, now, ct).ConfigureAwait(false);
        }

        _channel.EnqueueClaimed(queuedEvents);
    }
}