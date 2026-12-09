using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

[Event("plugboard.unclaimed-check-due")]
internal sealed record UnclaimedCheckDue;

internal static class UnclaimedCheck
{
    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.unclaimed-check", CheckAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task CheckAsync(UnclaimedCheckDue due, Func<IEventStoreContext> createContext, EventPublisher publisher,
        EventChannel channel, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        string[] subscriptions = channel.DurableSubscriptionNames();
        await using IEventStoreContext context = createContext();

        List<QueuedEvent> found = await context.EventQueue
            .AsNoTracking()
            .Where(queuedEvent => (queuedEvent.LockedBy == null) && ((queuedEvent.NotBefore == null) || (queuedEvent.NotBefore <= now)))
            .Where(queuedEvent => subscriptions.Contains(queuedEvent.Subscription))
            .OrderBy(queuedEvent => queuedEvent.Id)
            .Take(Claim.BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await Claim.PublishFoundAsync(publisher, found, ct).ConfigureAwait(false);
    }
}