namespace Plugboard.Events.Tests;

internal static class Eventually
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);

    public static async Task<TValue> ReadAsync<TValue>(Func<Task<TValue>> read, Func<TValue, bool> isExpected)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Timeout;
        TValue value = await read();

        while (!isExpected(value) && (DateTimeOffset.UtcNow < deadline))
        {
            await Task.Delay(PollInterval);
            value = await read();
        }

        return value;
    }
}
