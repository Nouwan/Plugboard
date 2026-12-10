namespace Plugboard.Events;

/// <summary>The settings of one subscribed handler; the subscription is built from them when the host starts.</summary>
public sealed class SubscriptionBuilder
{
    internal SubscriptionBuilder(string name, string eventName, Func<EventDelivery, SubscriptionContext, IServiceProvider, CancellationToken, Task> invoke)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        EventName = eventName;
        Invoke = invoke;
    }

    internal string Name { get; }

    internal string EventName { get; }

    internal TimeSpan MaxDuration { get; private set; } = SubscriptionDefaults.MaxDuration;

    internal int MaxAttempts { get; private set; } = SubscriptionDefaults.MaxAttempts;

    internal int? Workers { get; private set; }

    internal bool Durable { get; private set; } = true;

    internal Func<EventDelivery, SubscriptionContext, IServiceProvider, CancellationToken, Task> Invoke { get; }

    /// <summary>Cancels the handler after <paramref name="maxDuration"/>.</summary>
    public SubscriptionBuilder WithMaxDuration(TimeSpan maxDuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero);
        MaxDuration = maxDuration;
        return this;
    }

    /// <summary>Dead-letters a queued event after <paramref name="maxAttempts"/> attempts.</summary>
    public SubscriptionBuilder WithMaxAttempts(int maxAttempts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        MaxAttempts = maxAttempts;
        return this;
    }

    /// <summary>Runs the handler on <paramref name="workers"/> workers instead of the configured concurrency.</summary>
    public SubscriptionBuilder WithWorkers(int workers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
        Workers = workers;
        return this;
    }

    /// <summary>Hands events to the handler without storing them; an event is lost when its handler fails.</summary>
    public SubscriptionBuilder NotDurable()
    {
        Durable = false;
        return this;
    }
}

internal static class SubscriptionDefaults
{
    public static TimeSpan MaxDuration => TimeSpan.FromSeconds(30);

    public static int MaxAttempts => 5;
}