namespace Plugboard.Events;

/// <summary>The events an entity published, stored by the save of the context that tracks the entity.</summary>
public sealed class EventOutbox
{
    private readonly List<EventEnvelope> _published = [];
    private readonly List<DeliveryQueueItem> _deliveries = [];
    private readonly List<DeliveryQueueItem> _attached = [];

    /// <summary>The events published and not stored yet.</summary>
    public IReadOnlyList<EventEnvelope> Published => _published;

    /// <summary>Publishes <paramref name="integrationEvent"/> with the next save of the context that tracks the entity.</summary>
    public void Publish<TEvent>(TEvent integrationEvent) => _published.Add(EventEnvelope.Create(integrationEvent));

    internal Guid? Transaction { get; private set; }

    internal void SetDeliveries(EventEnvelope envelope, IReadOnlyList<DeliveryQueueItem> deliveries)
    {
        _deliveries.RemoveAll(delivery => delivery.EventId == envelope.Id);
        _deliveries.AddRange(deliveries);
    }

    internal IReadOnlyList<DeliveryQueueItem> Drain()
    {
        DeliveryQueueItem[] saved = _deliveries.ToArray();
        _deliveries.Clear();
        _published.Clear();
        return saved;
    }

    internal void Attach(Guid transaction)
    {
        _attached.AddRange(_deliveries);
        _deliveries.Clear();
        _published.Clear();
        Transaction = transaction;
    }

    internal IReadOnlyList<DeliveryQueueItem> Commit(Guid transaction)
    {
        if (Transaction != transaction)
        {
            return [];
        }

        DeliveryQueueItem[] saved = _attached.ToArray();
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

    internal void Reset()
    {
        _published.Clear();
        _deliveries.Clear();
        _attached.Clear();
        Transaction = null;
    }
}
