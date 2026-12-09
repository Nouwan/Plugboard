namespace Plugboard.Events;

internal sealed class EventChannel
{
    private readonly Dictionary<string, Subscription> _byName;
    private readonly NodeId _node = NodeId.Current;

    public EventChannel(IEnumerable<Subscription> subscriptions)
    {
        Subscriptions = subscriptions.ToArray();
        ThrowWhenNameIsTaken(Subscriptions);
        _byName = Subscriptions.ToDictionary(subscription => subscription.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<Subscription> Subscriptions { get; }

    private static void ThrowWhenNameIsTaken(IReadOnlyList<Subscription> subscriptions)
    {
        IEnumerable<string> duplicates = subscriptions
            .GroupBy(subscription => subscription.Name, StringComparer.Ordinal)
            .Where(sameName => sameName.Count() > 1)
            .Select(sameName => sameName.Key);

        if (duplicates.FirstOrDefault() is { } duplicate)
        {
            throw new InvalidOperationException(
                $"Subscription '{duplicate}' is registered more than once on this host; names are the key of a queued event and must be unique across modules.");
        }
    }

    private QueuedEvent CreateQueuedEvent(EventEnvelope envelope, Subscription subscription, DateTimeOffset now) =>
        subscription.Durable
            ? QueuedEvent.Create(envelope, subscription.Name, now)
            : QueuedEvent.CreateNotDurable(envelope, subscription.Name, _node, now);

    public bool IsDurable(QueuedEvent queuedEvent) => _byName[queuedEvent.Subscription].Durable;

    public bool CanTake(QueuedEvent queuedEvent) => _byName[queuedEvent.Subscription].CanTake(queuedEvent.Id);

    public string[] DurableSubscriptionNames() =>
        Subscriptions
            .Where(subscription => subscription.Durable)
            .Select(subscription => subscription.Name)
            .ToArray();

    public IReadOnlyList<QueuedEvent> CreateQueuedEvents(EventEnvelope envelope, DateTimeOffset now)
    {
        var queuedEvents = new List<QueuedEvent>();

        foreach (Subscription subscription in Subscriptions)
        {
            if (subscription.EventName == envelope.Name)
            {
                queuedEvents.Add(CreateQueuedEvent(envelope, subscription, now));
            }
        }

        return queuedEvents;
    }

    public void ClaimWhatFits(IReadOnlyList<QueuedEvent> stored, DateTimeOffset now)
    {
        var claimed = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (QueuedEvent queuedEvent in stored)
        {
            int taken = claimed.GetValueOrDefault(queuedEvent.Subscription);

            if (taken < _byName[queuedEvent.Subscription].FreeRoom)
            {
                queuedEvent.Reserve(_node, now);
                claimed[queuedEvent.Subscription] = taken + 1;
            }
        }
    }

    public void EnqueueClaimed(IReadOnlyList<QueuedEvent> queuedEvents)
    {
        foreach (QueuedEvent queuedEvent in queuedEvents)
        {
            if (queuedEvent.LockedBy is not null)
            {
                _byName[queuedEvent.Subscription].Enqueue(queuedEvent);
            }
        }
    }
}