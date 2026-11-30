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

    internal static void Retry(DeliveryQueueItem delivery, DateTimeOffset now)
    {
        DateTimeOffset notBefore = Backoff(delivery.Attempts, now);
        delivery.Retry(notBefore, now);
    }

    extension<TContext>(TContext context) where TContext : DbContext, IEventStoreContext
    {
        /// <summary>
        /// Retries the provided dead letter item by putting it back in the delivery queue
        /// </summary>
        /// <param name="deadLetter">deadLetter entry to be retried</param>
        /// <param name="ct">Cancellation token</param>
        public async Task RetryDeadLetterAsync(DeadLetter deadLetter, CancellationToken ct)
        {
            context.DeadLetters.Remove(deadLetter);
            context.DeliveryQueue.Add(DeliveryQueueItem.RetryDeadLetter(deadLetter));
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        internal void Finish(DeliveryQueueItem delivery, DateTimeOffset now)
        {
            context.DeliveryQueue.Remove(delivery);
            context.DeliveryHistory.Add(DeliveryHistory.Create(delivery, now));
        }

        internal void DeadLetter(DeliveryQueueItem delivery, Exception exception, DateTimeOffset now) =>
            context.DeadLetter(delivery, $"{exception.GetType().FullName}: {exception.Message}", now);

        internal void DeadLetter(DeliveryQueueItem delivery, string error, DateTimeOffset now)
        {
            context.DeliveryQueue.Remove(delivery);
            context.DeadLetters.Add(Plugboard.Events.DeadLetter.Create(delivery, error, now));
        }

        internal async Task ReserveAsync(DeliveryQueueItem delivery, NodeId node, DateTimeOffset now, CancellationToken ct)
        {
            delivery.Reserve(node, now);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}