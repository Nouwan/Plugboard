using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Plugboard.Events;

internal sealed class PublishingContextInterceptor(EventChannel channel, TimeProvider time)
    : SaveChangesInterceptor
{
    private static bool IsAdded(DbContext context, EventOutbox outbox, EventEnvelope envelope) =>
        outbox.QueuedEventsOf(envelope).Any(queuedEvent => context.Entry(queuedEvent).State != EntityState.Detached);

    private List<QueuedEvent> AddEvents(DbContext context, EventOutbox outbox)
    {
        var added = new List<QueuedEvent>();

        foreach (EventEnvelope envelope in outbox.Published)
        {
            if (IsAdded(context, outbox, envelope))
            {
                continue;
            }

            IReadOnlyList<QueuedEvent> queuedEvents = channel.CreateQueuedEvents(envelope, time.GetUtcNow());
            QueuedEvent[] stored = queuedEvents.Where(queuedEvent => channel.IsDurable(queuedEvent)).ToArray();
            context.Set<QueuedEvent>().AddRange(stored);
            outbox.SetQueuedEvents(envelope, queuedEvents);
            added.AddRange(stored);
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
        var added = new List<QueuedEvent>();

        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            RollbackAbandonedTransaction(context, outbox);
            added.AddRange(AddEvents(context, outbox));
        }

        channel.ClaimWhatFits(added, time.GetUtcNow());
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

            channel.EnqueueClaimed(outbox.Drain());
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
