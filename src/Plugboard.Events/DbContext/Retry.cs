using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using static Plugboard.Events.Jitter;

namespace Plugboard.Events;

internal static class Retry
{
    private static readonly TimeSpan[] Delays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
    ];

    private static Task WaitAsync(int failures, TimeProvider time, CancellationToken ct)
    {
        int index = Math.Min(failures, Delays.Length) - 1;
        return Task.Delay(Jittered(Delays[index]), time, ct);
    }

    internal static async Task<bool> SaveChangesRetryAsync(this IEventStoreContext context, TimeProvider time, CancellationToken ct)
    {
        int failures = 0;

        while (true)
        {
            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (Exception)
            {
                failures++;
                await WaitAsync(failures, time, ct).ConfigureAwait(false);
            }
        }
    }

    extension<TSource>(IQueryable<TSource> query) where TSource : class
    {
        internal async Task<int> ExecuteDeleteRetryAsync(TimeProvider time, CancellationToken ct)
        {
            int failures = 0;

            while (true)
            {
                try
                {
                    return await query.ExecuteDeleteAsync(ct).ConfigureAwait(false);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                catch (Exception)
                {
                    failures++;
                    await WaitAsync(failures, time, ct).ConfigureAwait(false);
                }
            }
        }

        internal async Task<int> ExecuteUpdateRetryAsync(Action<UpdateSettersBuilder<TSource>> setters, TimeProvider time, CancellationToken ct)
        {
            int failures = 0;

            while (true)
            {
                try
                {
                    return await query.ExecuteUpdateAsync(setters, ct).ConfigureAwait(false);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                catch (Exception)
                {
                    failures++;
                    await WaitAsync(failures, time, ct).ConfigureAwait(false);
                }
            }
        }
    }
}