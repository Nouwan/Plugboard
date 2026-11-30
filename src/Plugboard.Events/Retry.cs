using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Plugboard.Events;

internal static partial class Retry
{
    private static readonly TimeSpan ShortestDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(30);

    internal static async Task RetryForever(Func<CancellationToken, Task> call, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        TimeSpan delay = ShortestDelay;

        while (true)
        {
            try
            {
                await call(ct).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (IsDatabaseFailure(exception))
            {
                LogFailed(logger, exception, delay);
                await Task.Delay(delay, time, ct).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, LongestDelay.Ticks));
            }
        }
    }

    internal static bool IsDatabaseFailure(Exception exception) =>
        exception is (DbException or DbUpdateException or RetryLimitExceededException or TimeoutException) and not DbUpdateConcurrencyException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "A database call failed, trying again in {Delay}")]
    private static partial void LogFailed(ILogger logger, Exception exception, TimeSpan delay);
}
