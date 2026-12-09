namespace Plugboard.Events;

/// <summary>Configuration of plugboard events</summary>
public sealed class PlugboardEventsOptions
{
    /// <summary>How often this host writes its heartbeat. A host that misses six in a row is taken for dead.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How often this host looks for its queued events whose retry is due.</summary>
    public TimeSpan PostponedCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host looks for hosts without a heartbeat.</summary>
    public TimeSpan DeadHostCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host looks for queued events it reserved and no longer holds in memory.</summary>
    public TimeSpan StaleCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host looks for queued events no host has reserved.</summary>
    public TimeSpan UnclaimedCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A node without a heartbeat for this long is taken for dead and its queued events are freed: six times <see cref="HeartbeatInterval"/>.</summary>
    public TimeSpan NodeTimeout => HeartbeatInterval * 6;

    /// <summary>A queued event this node reserved this long ago and no longer holds in memory is queued again.</summary>
    public TimeSpan StaleEventTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How many workers a subscription gets unless it sets its own.</summary>
    public int Concurrency { get; set; } = 8;

    /// <summary>How many queued events the channel of one subscription holds; durable events that do not fit are stored unclaimed, others are dropped.</summary>
    public int ChannelCapacity { get; set; } = 1_000;
}