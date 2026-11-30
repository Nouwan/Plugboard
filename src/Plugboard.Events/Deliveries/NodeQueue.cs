using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

internal sealed class NodeQueue(IOptions<PlugboardEventsOptions> options)
{
    private readonly Channel<DeliveryQueueItem> _channel = Channel.CreateBounded<DeliveryQueueItem>(
        new BoundedChannelOptions(options.Value.ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
        });

    private readonly ConcurrentDictionary<Guid, bool> _inProgress = new();

    public async ValueTask EnqueueAsync(DeliveryQueueItem delivery, CancellationToken ct)
    {
        if (!_inProgress.TryAdd(delivery.Id, false))
        {
            return;
        }

        try
        {
            await _channel.Writer.WriteAsync(delivery, ct).ConfigureAwait(false);
        }
        catch
        {
            _inProgress.TryRemove(delivery.Id, out _);
            throw;
        }
    }

    public async ValueTask EnqueueAsync(IReadOnlyList<DeliveryQueueItem> deliveries, CancellationToken ct)
    {
        foreach (DeliveryQueueItem delivery in deliveries)
        {
            await EnqueueAsync(delivery, ct).ConfigureAwait(false);
        }
    }

    public async IAsyncEnumerable<DeliveryQueueItem> DeliverAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (DeliveryQueueItem delivery in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            _inProgress[delivery.Id] = true;
            yield return delivery;
        }
    }

    public void Complete(Guid deliveryId) => _inProgress.TryRemove(deliveryId, out _);
}
