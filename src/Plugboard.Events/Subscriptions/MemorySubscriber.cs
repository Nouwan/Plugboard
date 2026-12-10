using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

internal sealed partial class MemorySubscriber : ISubscriber
{
    private readonly Subscription _subscription;
    private readonly Func<EventDelivery, SubscriptionContext, IServiceProvider, CancellationToken, Task> _invoke;
    private readonly TimeSpan _maxDuration;
    private readonly int _workerCount;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MemorySubscriber> _logger;

    public MemorySubscriber(
        SubscriptionBuilder builder,
        EventRouter router,
        IOptions<PlugboardEventsOptions> options,
        IServiceScopeFactory scopes,
        ILogger<MemorySubscriber> logger)
    {
        _subscription = router.SubscriptionOf(builder.Name);
        _invoke = builder.Invoke;
        _maxDuration = builder.MaxDuration;
        _workerCount = builder.Workers ?? options.Value.Concurrency;
        _scopes = scopes;
        _logger = logger;
    }

    private async Task InvokeAsync(EventDelivery delivery, CancellationToken stoppingToken)
    {
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeLimit.CancelAfter(_maxDuration);

        await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
        var subscriptionContext = new SubscriptionContext(delivery.Id, delivery.OccurredAt, delivery.Attempts);

        await _invoke(delivery, subscriptionContext, scope.ServiceProvider, timeLimit.Token).ConfigureAwait(false);
    }

    private async Task HandleAsync(EventDelivery delivery, CancellationToken stoppingToken)
    {
        try
        {
            await InvokeAsync(delivery, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(stoppingToken);
        }
        catch (Exception exception)
        {
            LogDropped(exception, delivery.Name, _subscription.Name);
        }
    }

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        await foreach (EventDelivery delivery in _subscription.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await HandleAsync(delivery, stoppingToken).ConfigureAwait(false);
            _subscription.MarkAsDone(delivery);
        }
    }

    public Task RunAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, _workerCount).Select(_ => WorkAsync(stoppingToken)));

    [LoggerMessage(LogLevel.Warning, "Event {EventName} failed for {Subscription} and is dropped because the subscription is not durable")]
    partial void LogDropped(Exception exception, string eventName, string subscription);
}