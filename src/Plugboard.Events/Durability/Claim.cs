namespace Plugboard.Events;

[Event("plugboard.claimable-event-found")]
internal sealed record ClaimableEventFound(EventDelivery Event);

internal static class Claim
{
    internal const int BatchSize = 10;

    internal static async Task PublishFoundAsync(EventPublisher publisher, IReadOnlyList<EventDelivery> found,
        CancellationToken ct)
    {
        foreach (EventDelivery delivery in found)
        {
            await publisher.PublishAsync(new ClaimableEventFound(delivery), ct).ConfigureAwait(false);
        }
    }

    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.claim", ClaimAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task ClaimAsync(ClaimableEventFound found, EventRouter router, Func<IEventStoreContext> createContext,
        TimeProvider time, CancellationToken ct)
    {
        if (!router.CanTake(found.Event))
        {
            return;
        }

        await using IEventStoreContext context = createContext();
        int reserved = await context.ReserveAsync(found.Event, router.Node, time, ct).ConfigureAwait(false);

        if (reserved == 0)
        {
            return;
        }

        router.Enqueue(found.Event);
    }
}