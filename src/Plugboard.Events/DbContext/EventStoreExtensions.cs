using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

internal static class EventStoreExtensions
{
    private static readonly int[] BackoffInMinutes = [1, 2, 5, 10, 15, 30, 60];

    private static DateTimeOffset Backoff(int attempts, DateTimeOffset now)
    {
        int index = Math.Clamp(attempts - 1, 0, BackoffInMinutes.Length - 1);
        return now.AddMinutes(BackoffInMinutes[index]);
    }

    extension(IEventStoreContext context)
    {
        /// <summary>
        /// Retries the provided dead letter item by putting it back in the event queue
        /// </summary>
        /// <param name="deadLetter">deadLetter entry to be retried</param>
        /// <param name="ct">Cancellation token</param>
        public async Task RetryDeadLetterAsync(DeadLetter deadLetter, CancellationToken ct)
        {
            context.DeadLetters.Remove(deadLetter);
            context.EventQueue.Add(QueuedEvent.RetryDeadLetter(deadLetter));
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        internal async Task BeatAsync(NodeId node, TimeProvider time, CancellationToken ct)
        {
            DateTimeOffset now = time.GetUtcNow();

            int seen = await context.QueueNodes
                .Where(queueNode => queueNode.Id == node)
                .ExecuteUpdateAsync(setters => setters.SetProperty(queueNode => queueNode.LastSeen, now), ct)
                .ConfigureAwait(false);

            if (seen == 0)
            {
                context.QueueNodes.Add(new QueueNode { Id = node, LastSeen = now });
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }

        internal Task<int> ReleaseEventsAsync(NodeId node, TimeProvider time, CancellationToken ct)
        {
            DateTimeOffset now = time.GetUtcNow();
            NodeId? nobody = null;

            return context.EventQueue
                .Where(queuedEvent => queuedEvent.LockedBy == node)
                .ExecuteUpdateRetryAsync(setters => setters
                    .SetProperty(queuedEvent => queuedEvent.LockedBy, nobody)
                    .SetProperty(queuedEvent => queuedEvent.UpdatedAt, now), time, ct);
        }

        internal Task<int> RemoveNodeAsync(NodeId node, TimeProvider time, CancellationToken ct) =>
            context.QueueNodes
                .Where(queueNode => queueNode.Id == node)
                .ExecuteDeleteRetryAsync(time, ct);

        private IQueryable<QueuedEvent> WhereUnchanged(QueuedEvent queuedEvent)
        {
            Guid id = queuedEvent.Id;
            NodeId? lockedBy = queuedEvent.LockedBy;
            int attempts = queuedEvent.Attempts;

            return context.EventQueue
                .Where(stored => (stored.Id == id) && (stored.LockedBy == lockedBy) && (stored.Attempts == attempts));
        }

        internal Task<int> FinishAsync(QueuedEvent queuedEvent, TimeProvider time, CancellationToken ct) =>
            context.WhereUnchanged(queuedEvent).ExecuteDeleteRetryAsync(time, ct);

        internal Task<int> RetryAsync(QueuedEvent queuedEvent, TimeProvider time, CancellationToken ct)
        {
            DateTimeOffset now = time.GetUtcNow();
            DateTimeOffset? notBefore = Backoff(queuedEvent.Attempts, now);

            return context.WhereUnchanged(queuedEvent)
                .ExecuteUpdateRetryAsync(setters => setters
                    .SetProperty(stored => stored.NotBefore, notBefore)
                    .SetProperty(stored => stored.UpdatedAt, now), time, ct);
        }

        internal Task<bool> DeadLetterAsync(QueuedEvent queuedEvent, string error, TimeProvider time, CancellationToken ct)
        {
            context.EventQueue.Remove(queuedEvent);
            context.DeadLetters.Add(DeadLetter.Create(queuedEvent, error, time.GetUtcNow()));
            return context.SaveChangesRetryAsync(time, ct);
        }

        internal async Task<int> ReserveAsync(QueuedEvent queuedEvent, NodeId node, TimeProvider time, CancellationToken ct)
        {
            DateTimeOffset now = time.GetUtcNow();
            NodeId? lockedBy = node;
            DateTimeOffset? notBefore = null;

            int reserved = await context.WhereUnchanged(queuedEvent)
                .ExecuteUpdateRetryAsync(setters => setters
                    .SetProperty(stored => stored.LockedBy, lockedBy)
                    .SetProperty(stored => stored.NotBefore, notBefore)
                    .SetProperty(stored => stored.Attempts, stored => stored.Attempts + 1)
                    .SetProperty(stored => stored.UpdatedAt, now), time, ct)
                .ConfigureAwait(false);

            if (reserved == 1)
            {
                queuedEvent.Reserve(node, now);
            }

            return reserved;
        }
    }
}