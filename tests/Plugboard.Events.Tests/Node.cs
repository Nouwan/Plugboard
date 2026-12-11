using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Plugboard.Events.Tests;

internal sealed class Node : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private Node(IDatabase database, Action<SubscriptionsBuilder> subscribe)
    {
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(new FakeTimeProvider())
            .AddDbContextFactory<ShopContext>(database.Configure)
            .AddPlugboardEvents<ShopContext>()
            .AddPlugboardEventsTestsEvents()
            .AddSubscriptions(subscribe)
            .BuildServiceProvider();
    }

    private IReadOnlyList<IHostedService> HostedServices => _services.GetServices<IHostedService>().ToArray();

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

    public static async Task<Node> StartAsync(IDatabase database, Action<SubscriptionsBuilder> subscribe)
    {
        var node = new Node(database, subscribe);
        await node.StartAsync();
        return node;
    }

    public ShopContext CreateContext() => _services.GetRequiredService<IDbContextFactory<ShopContext>>().CreateDbContext();

    public async Task<IReadOnlyList<EventDelivery>> QueueAsync()
    {
        await using ShopContext context = CreateContext();
        return await context.EventQueue.AsNoTracking().ToListAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (IHostedService service in HostedServices.Reverse())
        {
            await service.StopAsync(CancellationToken.None);
        }

        await _services.DisposeAsync();
    }
}
