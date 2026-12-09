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
    }

    internal static async Task CheckAsync(StaleCheckDue due, Func<IEventStoreContext> createContext, EventPublisher publisher,
        IOptions<PlugboardEventsOptions> options, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset staleBefore = time.GetUtcNow() - options.Value.StaleEventTimeout;
        NodeId node = NodeId.Current;
        await using IEventStoreContext context = createContext();

        List<QueuedEvent> found = await context.EventQueue
            .AsNoTracking()
            .Where(queuedEvent => (queuedEvent.LockedBy == node) && (queuedEvent.NotBefore == null) && (queuedEvent.UpdatedAt < staleBefore))
            .OrderBy(queuedEvent => queuedEvent.UpdatedAt)
            .Take(Claim.BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await Claim.PublishFoundAsync(publisher, found, ct).ConfigureAwait(false);
    }
}