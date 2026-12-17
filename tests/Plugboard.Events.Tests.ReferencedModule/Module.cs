using Plugboard;

[assembly: PlugboardModule]

namespace Plugboard.Events.Tests.ReferencedModule;

[Event("referenced-module.event")]
public sealed record ModuleEvent(int Id);

public static class ModuleSubscriptions
{
    public const string Name = "referenced-module.subscription";

    [Subscribe]
    public static void Subscribe(SubscriptionsBuilder events) =>
        events.Subscribe(Name, static (ModuleEvent _) => Task.CompletedTask);
}