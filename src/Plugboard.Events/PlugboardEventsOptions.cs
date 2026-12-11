namespace Plugboard.Events;

/// <summary>Configuration of plugboard events</summary>
public sealed class PlugboardEventsOptions
{
    internal TimeSpan NodeTimeout => HeartbeatInterval * 6;

    /// <summary>How often this host writes its heartbeat. A host that misses six in a row is marked as dead.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How often this host that should be declared dead</summary>
    public TimeSpan DeadHostCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host looks for its queued events whose retry is due.</summary>
    public TimeSpan PostponedCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host looks for queued events no host has reserved.</summary>
    public TimeSpan UnclaimedCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this host checks if any deliveries are stale</summary>
    public TimeSpan StaleCheckInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Duration after which a delivery is marked as stale and requeued</summary>
    public TimeSpan StaleDeliveryTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How many workers a subscription gets unless it sets its own.</summary>
    public int Concurrency { get; set; } = 2;
}