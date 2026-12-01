using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Plugboard.Events.Jitter;
using static Plugboard.Events.Retry;

namespace Plugboard.Events;

/// <summary>
/// Periodically makes sure the in memory queue and database stay in sync.
/// </summary>
internal sealed partial class DeliveryQueueSweeper<TContext>(
    IDbContextFactory<TContext> contexts,
    NodeQueue queue,
    IOptions<PlugboardEventsOptions> options,
    TimeProvider time,
    ILogger<DeliveryQueueSweeper<TContext>> logger) : BackgroundService
    where TContext : DbContext, IEventStoreContext
{
    internal const int BatchSize = 5;

    private readonly PlugboardEventsOptions _options = options.Value;
    private readonly NodeId _node = NodeId.Current;

    private async Task SweepAsync(CancellationToken ct)
    {
        await RemoveDeadNodesAsync(ct).ConfigureAwait(false);
        await FreeDeliveriesWithoutNodeAsync(ct).ConfigureAwait(false);

        await RepeatUntilEmptyAsync(SweepPostponedAsync, ct).ConfigureAwait(false);
        await RepeatUntilEmptyAsync(SweepUnclaimedAsync, ct).ConfigureAwait(false);
        await RepeatUntilEmptyAsync(SweepNewAsync, ct).ConfigureAwait(false);

        await RequeueOldestStaleAsync(ct).ConfigureAwait(false);
    }

    private async Task RemoveDeadNodesAsync(CancellationToken ct)
    {
        DateTimeOffset lastSeenBefore = time.GetUtcNow() - _options.NodeTimeout;
        await using TContext context = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);

        await context.DeliveryNodes
            .Where(node => node.LastSeen < lastSeenBefore)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    private async Task FreeDeliveriesWithoutNodeAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        await using TContext context = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);

        NodeId[] owners = await context.DeliveryQueue
            .Where(delivery => delivery.LockedBy != null)
            .Select(delivery => delivery.LockedBy!.Value)
            .Distinct()
            .ToArrayAsync(ct)
            .ConfigureAwait(false);

        NodeId[] nodes = await context.DeliveryNodes
            .Select(node => node.Id)
            .ToArrayAsync(ct)
            .ConfigureAwait(false);

        NodeId[] ownersWithoutNode = [.. owners.Except(nodes)];

        if (ownersWithoutNode.Length == 0)
        {
            return;
        }

        int freed = await context.DeliveryQueue
            .Where(delivery => (delivery.LockedBy != null) && ownersWithoutNode.Contains(delivery.LockedBy.Value))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.LockedBy, (NodeId?)null)
                .SetProperty(delivery => delivery.UpdatedAt, now), ct)
            .ConfigureAwait(false);

        LogFreed(freed);
    }

    private static async Task RepeatUntilEmptyAsync(Func<CancellationToken, Task<int>> sweepPage, CancellationToken ct)
    {
        int count;
        do
        {
            try
            {
                count = await sweepPage(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return;
            }

        } while (count > 0);
    }

    private async Task RequeueOldestStaleAsync(CancellationToken ct)
    {
        DateTimeOffset staleBefore = time.GetUtcNow() - _options.StaleDeliveryTimeout;
        await using TContext context = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);

        List<DeliveryQueueItem> items = await context.DeliveryQueue
            .AsNoTracking()
            .Include(delivery => delivery.Event)
            .Where(delivery => delivery.UpdatedAt < staleBefore)
            .Where(delivery => delivery.LockedBy == _node)
            .Where(delivery => delivery.NotBefore == null)
            .OrderBy(delivery => delivery.UpdatedAt)
            .Take(BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await queue.EnqueueAsync(items, ct).ConfigureAwait(false);
    }

    private async Task<int> SweepPostponedAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        await using TContext context = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);

        List<DeliveryQueueItem> page = await context.DeliveryQueue
            .Include(delivery => delivery.Event)
            .Where(delivery => (delivery.LockedBy == _node) && (delivery.NotBefore <= now))
            .OrderBy(delivery => delivery.NotBefore)
            .Take(BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (DeliveryQueueItem delivery in page)
        {
            await PublishAsync(context, delivery, ct).ConfigureAwait(false);
        }

        return page.Count;
    }

    private async Task<int> SweepUnclaimedAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        await using TContext context = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);

        List<DeliveryQueueItem> page = await context.DeliveryQueue
            .Include(delivery => delivery.Event)
            .Where(delivery => (delivery.LockedBy == null) && (delivery.NotBefore <= now))
            .OrderBy(delivery => delivery.NotBefore)
            .Take(BatchSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (DeliveryQueueItem delivery in page)
        {
            await PublishAsync(context, delivery, ct).ConfigureAwait(false);
        }

        return page.Count;
    }

    private async Task<int> SweepNewAsync(CancellationToken cancellationToken)
    {
        await using TContext context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        List<DeliveryQueueItem> page = await context.DeliveryQueue
            .Include(delivery => delivery.Event)
            .Where(delivery => (delivery.LockedBy == null) && (delivery.NotBefore == null))
            .OrderBy(delivery => delivery.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (DeliveryQueueItem delivery in page)
        {
            await PublishAsync(context, delivery, cancellationToken).ConfigureAwait(false);
        }

        return page.Count;
    }

    private async Task PublishAsync(TContext context, DeliveryQueueItem delivery, CancellationToken cancellationToken)
    {
        await context.ReserveAsync(delivery, _node, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        context.Entry(delivery).State = EntityState.Detached;
        await queue.EnqueueAsync(delivery, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Jittered(_options.SweepInterval), time);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsDatabaseFailure(exception))
            {
                LogSweepFailed(exception);
            }

            timer.Period = Jittered(_options.SweepInterval);
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Freed {Freed} deliveries of nodes without a live heartbeat")]
    private partial void LogFreed(int freed);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The sweep failed on the database, trying again on the next sweep")]
    private partial void LogSweepFailed(Exception exception);
}