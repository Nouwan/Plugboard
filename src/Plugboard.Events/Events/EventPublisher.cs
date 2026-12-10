namespace Plugboard.Events;

/// <summary>Publishes events from code that has no entity to publish them on.</summary>
public sealed class EventPublisher
{
    private readonly EventRouter _router;
    private readonly Func<IEventStoreContext> _createContext;
    private readonly TimeProvider _time;

    internal EventPublisher(EventRouter router, Func<IEventStoreContext> createContext, TimeProvider time)
    {
        _router = router;
        _createContext = createContext;
        _time = time;
    }

    private async Task StoreAsync(IReadOnlyList<EventDelivery> stored, DateTimeOffset now, CancellationToken ct)
    {
        _router.ClaimWhatFits(stored, now);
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
        EventDeliveries deliveries = _router.CreateDeliveries(envelope, now);

        if (deliveries.Durable.Count > 0)
        {
            await StoreAsync(deliveries.Durable, now, ct).ConfigureAwait(false);
        }

        _router.Enqueue(deliveries);
    }
}