using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Plugboard.Events;

internal sealed class PublishingContextInterceptor(NodeQueue queue, IEnumerable<Subscription> subscriptions, TimeProvider time)
    : SaveChangesInterceptor
{
    private readonly Subscription[] _subscriptions = subscriptions.ToArray();
    private readonly NodeId _node = NodeId.Current;

    private DeliveryQueueItem[] CreateDeliveries(EventEnvelope envelope)
    {
        DateTimeOffset now = time.GetUtcNow();
        var deliveries = new List<DeliveryQueueItem>();

        foreach (Subscription subscription in _subscriptions)
        {
            if (subscription.EventName == envelope.Name)
            {
                deliveries.Add(DeliveryQueueItem.Create(envelope, subscription.Name, _node, now));
            }
        }

        return deliveries.ToArray();
    }

    private void AddEvents(DbContext context, EventOutbox outbox)
    {
        foreach (EventEnvelope envelope in outbox.Published)
        {
            if (context.Entry(envelope).State != EntityState.Detached)
            {
                continue;
            }

            DeliveryQueueItem[] deliveries = CreateDeliveries(envelope);
            context.Add(envelope);
            context.AddRange(deliveries);
            outbox.SetDeliveries(envelope, deliveries);
        }
    }

    private static void RollbackAbandonedTransaction(DbContext context, EventOutbox outbox)
    {
        if (outbox.Transaction is { } attached && (attached != context.Database.CurrentTransaction?.TransactionId))
        {
            outbox.Rollback(attached);
        }
    }

    private void BeforeSave(DbContext context)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            RollbackAbandonedTransaction(context, outbox);
            AddEvents(context, outbox);
        }
    }

    private async Task AfterSaveAsync(DbContext context)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            if (context.Database.CurrentTransaction is { } transaction)
            {
                outbox.Attach(transaction.TransactionId);
                continue;
            }

            await queue.EnqueueAsync(outbox.Drain(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        BeforeSave(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        BeforeSave(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        AfterSaveAsync(eventData.Context!).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await AfterSaveAsync(eventData.Context!).ConfigureAwait(false);
        return result;
    }
}
