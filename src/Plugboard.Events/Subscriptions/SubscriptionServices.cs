using System.ComponentModel;
using System.Reflection;

namespace Plugboard.Events;

/// <summary>Typed registration targets for generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SubscriptionServices
{
    /// <summary>Registers <paramref name="invoke"/> for <typeparamref name="TEvent"/> under <paramref name="name"/>.</summary>
    public static SubscriptionBuilder Register<TEvent>(SubscriptionsBuilder events, string name, Func<TEvent, SubscriptionContext, IServiceProvider, CancellationToken, Task> invoke) =>
        events.Add(new SubscriptionBuilder(name, typeof(TEvent).GetCustomAttribute<EventAttribute>()!.Name,
            (queuedEvent, context, scope, ct) => invoke(queuedEvent.Read<TEvent>(), context, scope, ct)));
}