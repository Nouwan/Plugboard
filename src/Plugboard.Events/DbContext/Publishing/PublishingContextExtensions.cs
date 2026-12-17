using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

internal static class PublishingContextExtensions
{
    internal static IReadOnlyList<EventOutbox> GetOutboxes(this DbContext context) =>
        context.ChangeTracker.Entries<IHaveEventOutbox>()
            .Select(static entry => entry.Entity.Events)
            .ToArray();
}
