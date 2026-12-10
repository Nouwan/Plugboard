using System.ComponentModel;
using System.Reflection;

namespace Plugboard.Events;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class SubscriptionServices
{
    public static SubscriptionBuilder Register<TEvent>(SubscriptionsBuilder events, string name, Func<TEvent, SubscriptionContext, IServiceProvider, CancellationToken, Task> invoke) =>
        events.Add(new SubscriptionBuilder(name, typeof(TEvent).GetCustomAttribute<EventAttribute>()!.Name,
            (delivery, context, scope, ct) => invoke(delivery.Read<TEvent>(), context, scope, ct)));
}