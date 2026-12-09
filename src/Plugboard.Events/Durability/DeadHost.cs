using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

[Event("plugboard.dead-host-check-due")]
internal sealed record DeadHostCheckDue;

[Event("plugboard.dead-host-found")]
internal sealed record DeadHostFound(NodeId Node);

internal static class DeadHost
{
    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.dead-host-check", CheckAsync).NotDurable().WithWorkers(1);
        events.Subscribe("plugboard.dead-host-release", ReleaseAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task CheckAsync(DeadHostCheckDue due, Func<IEventStoreContext> createContext, EventPublisher publisher,
        IOptions<PlugboardEventsOptions> options, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset lastSeenBefore = time.GetUtcNow() - options.Value.NodeTimeout;
        await using IEventStoreContext context = createContext();

        NodeId[] deadHosts = await context.QueueNodes
            .Where(queueNode => queueNode.LastSeen < lastSeenBefore)
            .Select(queueNode => queueNode.Id)
            .ToArrayAsync(ct)
            .ConfigureAwait(false);

        foreach (NodeId deadHost in deadHosts)
        {
            await publisher.PublishAsync(new DeadHostFound(deadHost), ct).ConfigureAwait(false);
        }
    }

    internal static async Task ReleaseAsync(DeadHostFound found, Func<IEventStoreContext> createContext, TimeProvider time, CancellationToken ct)
    {
        await using IEventStoreContext context = createContext();
        await context.ReleaseEventsAsync(found.Node, time, ct).ConfigureAwait(false);
        await context.RemoveNodeAsync(found.Node, time, ct).ConfigureAwait(false);
    }
}