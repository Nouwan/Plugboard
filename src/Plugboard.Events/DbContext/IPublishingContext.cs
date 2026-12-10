using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

/// <summary>
/// A DbContext publishing events
/// </summary>
public interface IPublishingContext
{
    DbSet<EventDelivery> EventQueue { get; }
}