using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

/// <summary>
/// A context that publishes events.
/// </summary>
public interface IPublishingContext
{
    /// <summary>The events waiting to be handled, one per subscription.</summary>
    DbSet<QueuedEvent> EventQueue { get; }
}