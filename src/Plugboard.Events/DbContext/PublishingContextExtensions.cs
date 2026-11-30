using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

internal static class PublishingContextExtensions
{
    internal static IReadOnlyList<EventOutbox> GetOutboxes(this DbContext context)
    {
        var publishing = (IPublishingContext)context;

        return context.ChangeTracker.Entries<IHaveEventOutbox>()
            .Select(static entry => entry.Entity.Events)
            .Append(publishing.Outbox)
            .ToArray();
    }
}
