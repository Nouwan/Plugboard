using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Plugboard.Events.Jitter;

namespace Plugboard.Events;

internal sealed partial class DurabilityService(
    EventRouter router,
    IEnumerable<ISubscriber> subscribers,
    EventPublisher publisher,
    Func<IEventStoreContext> createContext,
    IOptions<PlugboardEventsOptions> options,
    TimeProvider time,
    ILogger<DurabilityService> logger) : BackgroundService
{
    private readonly PlugboardEventsOptions _options = options.Value;
    private readonly NodeId _node = router.Node;

    private async Task PublishOnEveryTickAsync<TEvent>(TEvent due, TimeSpan interval, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval, time);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await publisher.PublishAsync(due, stoppingToken).ConfigureAwait(false);
        }
    }

    private Task[] StartSubscribers(CancellationToken stoppingToken) =>
        subscribers
            .Select(subscriber => subscriber.RunAsync(stoppingToken))
            .ToArray();

    private Task[] StartTimers(CancellationToken stoppingToken) =>
    [
        PublishOnEveryTickAsync(new HeartbeatDue(), _options.HeartbeatInterval, stoppingToken),
        PublishOnEveryTickAsync(new DeadHostCheckDue(), Jittered(_options.DeadHostCheckInterval), stoppingToken),
        PublishOnEveryTickAsync(new PostponedCheckDue(), Jittered(_options.PostponedCheckInterval), stoppingToken),
        PublishOnEveryTickAsync(new StaleCheckDue(), Jittered(_options.StaleCheckInterval), stoppingToken),
        PublishOnEveryTickAsync(new UnclaimedCheckDue(), Jittered(_options.UnclaimedCheckInterval), stoppingToken),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task[] subscribing = StartSubscribers(stoppingToken);
        Task[] timers = StartTimers(stoppingToken);
        Task[] running = subscribing.Concat(timers).ToArray();
        Task first = await Task.WhenAny(running).ConfigureAwait(false);

        if (first.IsFaulted)
        {
            await first.ConfigureAwait(false);
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using IEventStoreContext context = createContext();
        await context.BeatAsync(_node, time, cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using IEventStoreContext context = createContext();
            await context.ReleaseEventsAsync(_node, time, cancellationToken).ConfigureAwait(false);
            await context.RemoveNodeAsync(_node, time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogReleaseFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The queued events of this node could not be released on shutdown, other nodes take them over after the node timeout")]
    private partial void LogReleaseFailed(Exception exception);
}