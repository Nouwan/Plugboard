using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Plugboard.Events;

internal sealed class PublishingTransactionInterceptor(NodeQueue queue) : IDbTransactionInterceptor
{
    private async Task AfterCommitAsync(DbContext context, Guid transaction)
    {
        foreach (EventOutbox outbox in context.GetOutboxes())
        {
            await queue.EnqueueAsync(outbox.Commit(transaction), CancellationToken.None).ConfigureAwait(false);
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
        AfterCommitAsync(eventData.Context!, eventData.TransactionId).GetAwaiter().GetResult();

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        AfterCommitAsync(eventData.Context!, eventData.TransactionId);

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        AfterRollback(eventData.Context!, eventData.TransactionId);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        AfterRollback(eventData.Context!, eventData.TransactionId);
        return Task.CompletedTask;
    }
}