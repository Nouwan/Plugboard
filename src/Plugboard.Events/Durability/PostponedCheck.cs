using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

[Event("plugboard.postponed-check-due")]
internal sealed record PostponedCheckDue;

internal static class PostponedCheck
{
    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.postponed-check", CheckAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task CheckAsync(PostponedCheckDue due, Func<IEventStoreContext> createContext, EventPublisher publisher,
        TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        NodeId node = NodeId.Current;
        await using IEventStoreContext context = createContext();

        List<QueuedEvent> found = await context.EventQueue
            .AsNoTracking()
            .Where(queuedEvent => (queuedEvent.LockedBy == node) && (queuedEvent.NotBefore <= now))
            .OrderBy(queuedEvent => queuedEvent.NotBefore)
            .Take(Claim.BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await Claim.PublishFoundAsync(publisher, found, ct).ConfigureAwait(false);
    }
}