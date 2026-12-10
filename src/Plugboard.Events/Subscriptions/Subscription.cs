using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

internal sealed class Subscription
{
    private readonly Channel<EventDelivery> _channel;
    private readonly ConcurrentDictionary<Guid, bool> _inProgress = new();
    private const int Capacity = 10_000;

    public Subscription(SubscriptionBuilder builder, IOptions<PlugboardEventsOptions> options)
    {
        Name = builder.Name;
        EventName = builder.EventName;
        Durable = builder.Durable;

        _channel = Channel.CreateBounded<EventDelivery>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
            });
    }

    public string Name { get; }

    public string EventName { get; }

    public bool Durable { get; }

    internal int FreeRoom => Capacity - _channel.Reader.Count;

    internal bool CanTake(Guid eventId) => (FreeRoom > 0) && !_inProgress.ContainsKey(eventId);

    internal void Enqueue(EventDelivery delivery)
    {
        if (!_inProgress.TryAdd(delivery.Id, false))
        {
            return;
        }

        if (!_channel.Writer.TryWrite(delivery))
        {
            _inProgress.TryRemove(delivery.Id, out _);
        }
    }

    internal async IAsyncEnumerable<EventDelivery> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (EventDelivery delivery in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            _inProgress.TryUpdate(delivery.Id, newValue: true, comparisonValue: false);
            yield return delivery;
        }
    }

    internal void MarkAsDone(EventDelivery delivery) => _inProgress.TryRemove(delivery.Id, out _);
}