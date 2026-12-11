using System.Threading.Channels;

namespace Plugboard.Events.Tests;

internal sealed class Handled<TEvent>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Channel<TEvent> _events = Channel.CreateUnbounded<TEvent>();

    public Task RecordAsync(TEvent handled)
    {
        _events.Writer.TryWrite(handled);
        return Task.CompletedTask;
    }

    public Task FailAsync(TEvent handled)
    {
        _events.Writer.TryWrite(handled);
        return Task.FromException(new InvalidOperationException("The handler failed."));
    }

    public Task NeverFinishAsync(TEvent handled, CancellationToken ct)
    {
        _events.Writer.TryWrite(handled);
        return Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
    }

    public async Task<TEvent> NextAsync()
    {
        using var timeout = new CancellationTokenSource(Timeout);
        return await _events.Reader.ReadAsync(timeout.Token);
    }
}
