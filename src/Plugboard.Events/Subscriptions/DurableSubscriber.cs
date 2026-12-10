using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

internal sealed partial class DurableSubscriber : ISubscriber
{
    private readonly Subscription _subscription;
    private readonly Func<EventDelivery, SubscriptionContext, IServiceProvider, CancellationToken, Task> _invoke;
    private readonly TimeSpan _maxDuration;
    private readonly int _maxAttempts;
    private readonly int _workerCount;
    private readonly Func<IEventStoreContext> _createContext;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<DurableSubscriber> _logger;

    public DurableSubscriber(
        SubscriptionBuilder builder,
        EventRouter router,
        IOptions<PlugboardEventsOptions> options,
        Func<IEventStoreContext> createContext,
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<DurableSubscriber> logger)
    {
        _subscription = router.SubscriptionOf(builder.Name);
        _invoke = builder.Invoke;
        _maxDuration = builder.MaxDuration;
        _maxAttempts = builder.MaxAttempts;
        _workerCount = builder.Workers ?? options.Value.Concurrency;
        _createContext = createContext;
        _scopes = scopes;
        _time = time;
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
        await using IEventStoreContext context = _createContext();

        if (delivery.Attempts > _maxAttempts)
        {
            await context.DeadLetterAsync(delivery, $"Attempt {delivery.Attempts} is past the limit of {_maxAttempts}.", _time, stoppingToken).ConfigureAwait(false);
            return;
        }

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
            if (delivery.Attempts >= _maxAttempts)
            {
                await context.DeadLetterAsync(delivery, $"{exception.GetType().FullName}: {exception.Message}", _time, stoppingToken).ConfigureAwait(false);
            }
            else
            {
                await context.RetryAsync(delivery, _time, stoppingToken).ConfigureAwait(false);
            }

            return;
        }

        await context.FinishAsync(delivery, _time, stoppingToken).ConfigureAwait(false);
        LogDelivered(delivery.Id, delivery.Name, _subscription.Name, delivery.Attempts);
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

    [LoggerMessage(LogLevel.Information, "Event {EventName} with id {EventId} ran for {Subscription} on attempt {Attempt}")]
    partial void LogDelivered(Guid eventId, string eventName, string subscription, int attempt);
}