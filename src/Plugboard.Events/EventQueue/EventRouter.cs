namespace Plugboard.Events;

internal sealed class EventRouter
{
    private readonly Subscription[] _subscriptions;
    private readonly Dictionary<string, Subscription> _byName;

    public EventRouter(IEnumerable<Subscription> subscriptions)
    {
        _subscriptions = subscriptions.ToArray();
        ThrowWhenNameIsTaken(_subscriptions);
        _byName = _subscriptions.ToDictionary(subscription => subscription.Name, StringComparer.Ordinal);
    }

    public NodeId Node { get; } = NodeId.Create();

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

    private static bool IsReserved(EventDelivery delivery) => delivery.LockedBy is not null;

    public Subscription SubscriptionOf(string name) => _byName[name];

    public bool CanTake(EventDelivery delivery) => _byName[delivery.Subscription].CanTake(delivery.Id);

    public string[] DurableSubscriptionNames() =>
        _subscriptions
            .Where(subscription => subscription.Durable)
            .Select(subscription => subscription.Name)
            .ToArray();

    public EventDeliveries CreateDeliveries(EventEnvelope envelope, DateTimeOffset now)
    {
        var durable = new List<EventDelivery>();
        var notDurable = new List<EventDelivery>();

        foreach (Subscription subscription in _subscriptions.Where(subscription => subscription.EventName == envelope.Name))
        {
            if (subscription.Durable)
            {
                durable.Add(EventDelivery.Create(envelope, subscription.Name, now));
            }
            else
            {
                notDurable.Add(EventDelivery.CreateNotDurable(envelope, subscription.Name, Node, now));
            }
        }

        return new EventDeliveries(durable, notDurable);
    }

    public void ClaimWhatFits(IReadOnlyList<EventDelivery> stored, DateTimeOffset now)
    {
        var claimed = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (EventDelivery delivery in stored)
        {
            int taken = claimed.GetValueOrDefault(delivery.Subscription);

            if (taken < _byName[delivery.Subscription].FreeRoom)
            {
                delivery.Reserve(Node, now);
                claimed[delivery.Subscription] = taken + 1;
            }
        }
    }

    public void Enqueue(EventDelivery delivery) => _byName[delivery.Subscription].Enqueue(delivery);

    public void Enqueue(EventDeliveries deliveries)
    {
        foreach (EventDelivery delivery in deliveries.NotDurable)
        {
            Enqueue(delivery);
        }

        foreach (EventDelivery delivery in deliveries.Durable.Where(IsReserved))
        {
            Enqueue(delivery);
        }
    }

    public void Enqueue(IReadOnlyList<EventDeliveries> saved)
    {
        foreach (EventDeliveries deliveries in saved)
        {
            Enqueue(deliveries);
        }
    }
}