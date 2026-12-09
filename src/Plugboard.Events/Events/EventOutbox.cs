namespace Plugboard.Events;

/// <summary>The events an entity published, stored by the save of the context that tracks the entity.</summary>
public sealed class EventOutbox
{
    private readonly List<EventEnvelope> _published = [];
    private readonly Dictionary<EventEnvelope, IReadOnlyList<QueuedEvent>> _queued = [];
    private readonly List<QueuedEvent> _attached = [];

    /// <summary>The events published and not stored yet.</summary>
    public IReadOnlyList<EventEnvelope> Published => _published;

    /// <summary>Publishes <paramref name="integrationEvent"/> with the next save of the context that tracks the entity.</summary>
    public void Publish<TEvent>(TEvent integrationEvent) => _published.Add(EventEnvelope.Create(integrationEvent));

    internal Guid? Transaction { get; private set; }

    internal IReadOnlyList<QueuedEvent> QueuedEventsOf(EventEnvelope envelope) => _queued.GetValueOrDefault(envelope, []);

    internal void SetQueuedEvents(EventEnvelope envelope, IReadOnlyList<QueuedEvent> queuedEvents) => _queued[envelope] = queuedEvents;

    internal IReadOnlyList<QueuedEvent> Drain()
    {
        QueuedEvent[] saved = _queued.Values.SelectMany(static queuedEvents => queuedEvents).ToArray();
        _queued.Clear();
        _published.Clear();
        return saved;
    }

    internal void Attach(Guid transaction)
    {
        _attached.AddRange(Drain());
        Transaction = transaction;
    }

    internal IReadOnlyList<QueuedEvent> Commit(Guid transaction)
    {
        if (Transaction != transaction)
        {
            return [];
        }

        QueuedEvent[] saved = _attached.ToArray();
        Rollback(transaction);
        return saved;
    }

    internal void Rollback(Guid transaction)
    {
        if (Transaction != transaction)
        {
            return;
        }

        _attached.Clear();
        Transaction = null;
    }
}
