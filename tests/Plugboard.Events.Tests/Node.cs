using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Plugboard.Events.Tests;

internal sealed class Node : IAsyncDisposable
{
    private static readonly TimeSpan OnlyWhenPublished = TimeSpan.FromDays(1);

    private readonly ServiceProvider _services;
    private readonly TimeProvider _clock;

    private Node(IDatabase database, TimeProvider clock, Action<SubscriptionsBuilder> subscribe)
    {
        _clock = clock;
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(clock)
            .AddDbContextFactory<ShopContext>(database.Configure)
            .AddPlugboardEvents<ShopContext>(RunChecksOnlyWhenPublished)
            .AddPlugboardEventsTestsEvents()
            .AddSubscriptions(subscribe)
            .BuildServiceProvider();
    }

    private IReadOnlyList<IHostedService> HostedServices => _services.GetServices<IHostedService>().ToArray();

    public NodeId Id => _services.GetRequiredService<EventRouter>().Node;

    private static void RunChecksOnlyWhenPublished(PlugboardEventsOptions options)
    {
        options.DeadHostCheckInterval = OnlyWhenPublished;
        options.PostponedCheckInterval = OnlyWhenPublished;
        options.StaleCheckInterval = OnlyWhenPublished;
        options.UnclaimedCheckInterval = OnlyWhenPublished;
    }

    private async Task CreateTablesAsync()
    {
        await using ShopContext context = CreateContext();
        await context.Database.EnsureCreatedAsync();
    }

    private async Task StartAsync()
    {
        await CreateTablesAsync();

        foreach (IHostedService service in HostedServices)
        {
            await service.StartAsync(CancellationToken.None);
        }
    }

    public static async Task<Node> StartAsync(IDatabase database, TimeProvider clock, Action<SubscriptionsBuilder> subscribe)
    {
        var node = new Node(database, clock, subscribe);
        await node.StartAsync();
        return node;
    }

    public ShopContext CreateContext() => _services.GetRequiredService<IDbContextFactory<ShopContext>>().CreateDbContext();

    public async Task PlaceOrderAsync(int id)
    {
        await using ShopContext context = CreateContext();
        context.Orders.Add(Order.Place(id));
        await context.SaveChangesAsync();
    }

    public async Task StoreOrderWithoutEventAsync(int id)
    {
        await using ShopContext context = CreateContext();
        context.Orders.Add(new Order { Id = id });
        await context.SaveChangesAsync();
    }

    public Task PublishAsync<TEvent>(TEvent published) =>
        _services.GetRequiredService<EventPublisher>().PublishAsync(published, CancellationToken.None);

    public async Task HoldWithoutQueueingAsync<TEvent>(TEvent published, string subscription)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        var delivery = EventDelivery.Create(EventEnvelope.Create(published), subscription, now);
        delivery.Reserve(Id, now);

        await using ShopContext context = CreateContext();
        context.EventQueue.Add(delivery);
        await context.SaveChangesAsync();
    }

    public async Task RetryAsync(DeadLetter deadLetter)
    {
        await using ShopContext context = CreateContext();
        await context.RetryDeadLetterAsync(deadLetter, CancellationToken.None);
    }

    public async Task RemoveFromNodesAsync()
    {
        await using ShopContext context = CreateContext();
        await context.RemoveNodeAsync(Id, _clock, CancellationToken.None);
    }

    public async Task<IReadOnlyList<EventDelivery>> QueueAsync()
    {
        await using ShopContext context = CreateContext();
        return await context.EventQueue.AsNoTracking().ToListAsync();
    }

    public async Task<IReadOnlyList<DeadLetter>> DeadLettersAsync()
    {
        await using ShopContext context = CreateContext();
        return await context.DeadLetters.AsNoTracking().ToListAsync();
    }

    public async Task<IReadOnlyList<QueueNode>> NodesAsync()
    {
        await using ShopContext context = CreateContext();
        return await context.QueueNodes.AsNoTracking().ToListAsync();
    }

    public async Task StopAsync()
    {
        foreach (IHostedService service in HostedServices.Reverse())
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    public ValueTask CrashAsync() => _services.DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _services.DisposeAsync();
    }
}