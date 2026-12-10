using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Plugboard.Events;

internal sealed class PublishingContextInterceptor(EventRouter router, TimeProvider time)
    : SaveChangesInterceptor
{
    private static bool IsAdded(DbContext context, EventOutbox outbox, EventEnvelope envelope) =>
        outbox.DeliveriesOf(envelope) is { } deliveries
        && deliveries.Durable.Any(delivery => context.Entry(delivery).State != EntityState.Detached);

    private List<EventDelivery> AddEvents(DbContext context, EventOutbox outbox)
    {
        var added = new List<EventDelivery>();

        foreach (EventEnvelope envelope in outbox.Published)
        {
            if (IsAdded(context, outbox, envelope))
            {
                continue;
            }

            EventDeliveries deliveries = router.CreateDeliveries(envelope, time.GetUtcNow());
            context.Set<EventDelivery>().AddRange(deliveries.Durable);
            outbox.SetDeliveries(envelope, deliveries);
            added.AddRange(deliveries.Durable);
        }

        return added;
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
        var added = new List<EventDelivery>();

        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            RollbackAbandonedTransaction(context, outbox);
            added.AddRange(AddEvents(context, outbox));
        }

        router.ClaimWhatFits(added, time.GetUtcNow());
    }

    private void AfterSave(DbContext context)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            if (context.Database.CurrentTransaction is { } transaction)
            {
                outbox.Attach(transaction.TransactionId);
                continue;
            }

            router.Enqueue(outbox.Drain());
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
        AfterSave(eventData.Context!);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        AfterSave(eventData.Context!);
        return ValueTask.FromResult(result);
    }
}
