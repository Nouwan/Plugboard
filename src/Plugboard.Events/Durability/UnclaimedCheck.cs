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
        EventRouter router, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        string[] subscriptions = router.DurableSubscriptionNames();
        await using IEventStoreContext context = createContext();

        List<EventDelivery> found = await context.EventQueue
            .AsNoTracking()
            .Where(delivery => (delivery.LockedBy == null) && ((delivery.NotBefore == null) || (delivery.NotBefore <= now)))
            .Where(delivery => subscriptions.Contains(delivery.Subscription))
            .OrderBy(delivery => delivery.Id)
            .Take(Claim.BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await Claim.PublishFoundAsync(publisher, found, ct).ConfigureAwait(false);
    }
}