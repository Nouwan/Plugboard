using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

/// <summary>
/// The one context that owns the event tables: its migrations create them, and the subscriptions store their outcomes on it. Given to
/// <c>AddPlugboardEvents</c>.
/// </summary>
public interface IEventStoreContext : IAsyncDisposable
{
    /// <summary>The queued events that failed for the last time.</summary>
    DbSet<DeadLetter> DeadLetters { get; }

    /// <summary>The hosts running subscriptions and their last heartbeat.</summary>
    DbSet<QueueNode> QueueNodes { get; }

    /// <summary>The events waiting to be handled, one per subscription.</summary>
    DbSet<EventDelivery> EventQueue { get; }

    /// <summary>Saves the tracked changes; every <see cref="DbContext"/> already has it.</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}