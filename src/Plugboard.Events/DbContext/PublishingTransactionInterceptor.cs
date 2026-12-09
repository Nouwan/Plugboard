using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Plugboard.Events;

internal sealed class PublishingTransactionInterceptor(EventChannel channel) : IDbTransactionInterceptor
{
    private void AfterCommit(DbContext context, Guid transaction)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            channel.EnqueueClaimed(outbox.Commit(transaction));
        }
    }

    private static void AfterRollback(DbContext context, Guid transaction)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            outbox.Rollback(transaction);
        }
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        AfterCommit(eventData.Context!, eventData.TransactionId);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        AfterCommit(eventData.Context!, eventData.TransactionId);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        AfterRollback(eventData.Context!, eventData.TransactionId);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        AfterRollback(eventData.Context!, eventData.TransactionId);
        return Task.CompletedTask;
    }
}