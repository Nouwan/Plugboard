namespace Plugboard.Events;

/// <summary>The events an entity published, stored by the save of the context that tracks the entity.</summary>
public sealed class EventOutbox
{
    private readonly List<EventEnvelope> _published = [];
    private readonly Dictionary<EventEnvelope, EventDeliveries> _deliveries = [];
    private readonly List<EventDeliveries> _attached = [];

    internal IReadOnlyList<EventEnvelope> Published => _published;

    /// <summary>Publishes <paramref name="integrationEvent"/> with the next save of the context that tracks the entity.</summary>
    public void Publish<TEvent>(TEvent integrationEvent) => _published.Add(EventEnvelope.Create(integrationEvent));

    internal Guid? Transaction { get; private set; }

    internal EventDeliveries? DeliveriesOf(EventEnvelope envelope) => _deliveries.GetValueOrDefault(envelope);

    internal void SetDeliveries(EventEnvelope envelope, EventDeliveries deliveries) => _deliveries[envelope] = deliveries;

    internal IReadOnlyList<EventDeliveries> Drain()
    {
        EventDeliveries[] saved = _deliveries.Values.ToArray();
        _deliveries.Clear();
        _published.Clear();
        return saved;
    }

    internal void Attach(Guid transaction)
    {
        _attached.AddRange(Drain());
        Transaction = transaction;
    }

    internal IReadOnlyList<EventDeliveries> Commit(Guid transaction)
    {
        if (Transaction != transaction)
        {
            return [];
        }

        EventDeliveries[] saved = _attached.ToArray();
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
