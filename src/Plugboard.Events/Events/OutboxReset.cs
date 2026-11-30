using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Plugboard.Events;

internal sealed class OutboxReset(ICurrentDbContext current) : IResettableService
{
    public void ResetState()
    {
        var publishing = (IPublishingContext)current.Context;
        publishing.Outbox.Reset();
    }

    public Task ResetStateAsync(CancellationToken cancellationToken = default)
    {
        ResetState();
        return Task.CompletedTask;
    }
}
