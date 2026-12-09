using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

/// <summary>One subscribed handler with its own queue and the workers that run it.</summary>
public sealed partial class Subscription
{
    private readonly Func<QueuedEvent, SubscriptionContext, IServiceProvider, CancellationToken, Task> _invoke;
    private readonly Func<IEventStoreContext> _createContext;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<Subscription> _logger;
    private readonly Channel<QueuedEvent> _channel;
    private readonly ConcurrentDictionary<Guid, bool> _inProgress = new();
    private readonly int _capacity;
    private readonly int _workerCount;
    private Task[] _workers = [];

    /// <summary>Builds the subscription from its settings; called by the container.</summary>
    public Subscription(
        SubscriptionBuilder builder,
        IOptions<PlugboardEventsOptions> options,
        Func<IEventStoreContext> createContext,
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<Subscription> logger)
    {
        Name = builder.Name;
        EventName = builder.EventName;
        MaxDuration = builder.MaxDuration;
        MaxAttempts = builder.MaxAttempts;
        Durable = builder.Durable;
        _invoke = builder.Invoke;
        _createContext = createContext;
        _scopes = scopes;
        _time = time;
        _logger = logger;
        _capacity = options.Value.ChannelCapacity;
        _workerCount = builder.Workers ?? options.Value.Concurrency;

        _channel = Channel.CreateBounded<QueuedEvent>(
            new BoundedChannelOptions(_capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
            });
    }

    /// <summary>The stable name of the subscription.</summary>
    public string Name { get; }

    /// <summary>The name of the event handled.</summary>
    public string EventName { get; }

    /// <summary>How long the handler may run before it is cancelled and the attempt counts as failed.</summary>
    public TimeSpan MaxDuration { get; }

    /// <summary>Attempts after which a queued event is dead-lettered instead of retried.</summary>
    public int MaxAttempts { get; }

    /// <summary>Whether events are stored before they are handled.</summary>
    public bool Durable { get; }

    internal int FreeRoom => _capacity - _channel.Reader.Count;

    private async Task InvokeAsync(QueuedEvent queuedEvent, CancellationToken stoppingToken)
    {
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeLimit.CancelAfter(MaxDuration);

        await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
        var subscriptionContext = new SubscriptionContext(queuedEvent.Id, queuedEvent.OccurredAt, queuedEvent.Attempts);

        await _invoke(queuedEvent, subscriptionContext, scope.ServiceProvider, timeLimit.Token).ConfigureAwait(false);
    }

    private async Task RunNotDurableAsync(QueuedEvent queuedEvent, CancellationToken stoppingToken)
    {
        try
        {
            await InvokeAsync(queuedEvent, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(stoppingToken);
        }
        catch (Exception exception)
        {
            LogDropped(exception, queuedEvent.Name, Name);
        }
    }

    private async Task RunDurableAsync(QueuedEvent queuedEvent, CancellationToken stoppingToken)
    {
        await using IEventStoreContext context = _createContext();

        if (queuedEvent.Attempts > MaxAttempts)
        {
            await context.DeadLetterAsync(queuedEvent, $"Attempt {queuedEvent.Attempts} is past the limit of {MaxAttempts}.", _time, stoppingToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await InvokeAsync(queuedEvent, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(stoppingToken);
        }
        catch (Exception exception)
        {
            if (queuedEvent.Attempts >= MaxAttempts)
            {
                await context.DeadLetterAsync(queuedEvent, $"{exception.GetType().FullName}: {exception.Message}", _time, stoppingToken).ConfigureAwait(false);
            }
            else
            {
                await context.RetryAsync(queuedEvent, _time, stoppingToken).ConfigureAwait(false);
            }

            return;
        }

        await context.FinishAsync(queuedEvent, _time, stoppingToken).ConfigureAwait(false);
        LogDelivered(queuedEvent.Id, queuedEvent.Name, Name, queuedEvent.Attempts);
    }

    private Task RunAsync(QueuedEvent queuedEvent, CancellationToken stoppingToken) =>
        Durable
            ? RunDurableAsync(queuedEvent, stoppingToken)
            : RunNotDurableAsync(queuedEvent, stoppingToken);

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        await foreach (QueuedEvent queuedEvent in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await RunAsync(queuedEvent, stoppingToken).ConfigureAwait(false);
            _inProgress.TryRemove(queuedEvent.Id, out _);
        }
    }

    internal bool CanTake(Guid eventId) => (FreeRoom > 0) && !_inProgress.ContainsKey(eventId);

    internal void Enqueue(QueuedEvent queuedEvent)
    {
        if (!_inProgress.TryAdd(queuedEvent.Id, false))
        {
            return;
        }

        if (!_channel.Writer.TryWrite(queuedEvent))
        {
            _inProgress.TryRemove(queuedEvent.Id, out _);
        }
    }

    internal Task StartWorkers(CancellationToken stoppingToken)
    {
        _workers = Enumerable.Range(0, _workerCount)
            .Select(_ => WorkAsync(stoppingToken))
            .ToArray();

        return Task.WhenAll(_workers);
    }

    [LoggerMessage(LogLevel.Information, "Event {EventName} with id {EventId} ran for {Subscription} on attempt {Attempt}")]
    partial void LogDelivered(Guid eventId, string eventName, string subscription, int attempt);

    [LoggerMessage(LogLevel.Warning, "Event {EventName} failed for {Subscription} and is dropped because the subscription is not durable")]
    partial void LogDropped(Exception exception, string eventName, string subscription);
}