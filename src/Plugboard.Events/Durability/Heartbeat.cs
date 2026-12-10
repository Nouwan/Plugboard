namespace Plugboard.Events;

[Event("plugboard.heartbeat-due")]
internal sealed record HeartbeatDue;

internal static class Heartbeat
{
    [Subscribe]
    internal static void Subscribe(SubscriptionsBuilder events)
    {
        events.Subscribe("plugboard.heartbeat", WriteAsync).NotDurable().WithWorkers(1);
    }

    internal static async Task WriteAsync(HeartbeatDue due, EventRouter router, Func<IEventStoreContext> createContext, TimeProvider time, CancellationToken ct)
    {
        await using IEventStoreContext context = createContext();
        await context.BeatAsync(router.Node, time, ct).ConfigureAwait(false);
    }
}