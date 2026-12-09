namespace Plugboard.Events;

[Event("plugboard.claimable-event-found")]
internal sealed record ClaimableEventFound(QueuedEvent Event);

internal static class Claim
{
    internal const int BatchSize = 10;

    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.claim", ClaimAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task PublishFoundAsync(EventPublisher publisher, IReadOnlyList<QueuedEvent> found, CancellationToken ct)
    {
        foreach (QueuedEvent queuedEvent in found)
        {
            await publisher.PublishAsync(new ClaimableEventFound(queuedEvent), ct).ConfigureAwait(false);
        }
    }

    internal static async Task ClaimAsync(ClaimableEventFound found, EventChannel channel, Func<IEventStoreContext> createContext,
        TimeProvider time, CancellationToken ct)
    {
        if (!channel.CanTake(found.Event))
        {
            return;
        }

        await using IEventStoreContext context = createContext();
        int reserved = await context.ReserveAsync(found.Event, NodeId.Current, time, ct).ConfigureAwait(false);

        if (reserved == 0)
        {
            return;
        }

        channel.EnqueueClaimed([found.Event]);
    }
}