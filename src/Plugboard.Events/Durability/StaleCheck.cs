using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

[Event("plugboard.stale-check-due")]
internal sealed record StaleCheckDue;

internal static class StaleCheck
{
    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.stale-check", CheckAsync).NotDurable().WithWorkers(1);
        events.Subscribe("plugboard.unknown-node-release", ReleaseFromUnknownNodesAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task CheckAsync(StaleCheckDue due, EventRouter router, Func<IEventStoreContext> createContext, EventPublisher publisher,
        IOptions<PlugboardEventsOptions> options, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset staleBefore = time.GetUtcNow() - options.Value.StaleDeliveryTimeout;
        NodeId node = router.Node;
        await using IEventStoreContext context = createContext();

        List<EventDelivery> found = await context.EventQueue
            .AsNoTracking()
            .Where(delivery => (delivery.LockedBy == node) && (delivery.NotBefore == null) && (delivery.UpdatedAt < staleBefore))
            .OrderBy(delivery => delivery.UpdatedAt)
            .Take(Claim.BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await Claim.PublishFoundAsync(publisher, found, ct).ConfigureAwait(false);
    }

    internal static async Task ReleaseFromUnknownNodesAsync(StaleCheckDue due, Func<IEventStoreContext> createContext, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        NodeId? nobody = null;
        await using IEventStoreContext context = createContext();
        IQueryable<QueueNode> nodes = context.QueueNodes;

        await context.EventQueue
            .Where(delivery => (delivery.LockedBy != null) && !nodes.Any(node => node.Id == delivery.LockedBy))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.LockedBy, nobody)
                .SetProperty(delivery => delivery.UpdatedAt, now), ct)
            .ConfigureAwait(false);
    }
}