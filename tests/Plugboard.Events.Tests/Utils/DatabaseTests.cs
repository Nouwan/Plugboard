using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

internal abstract class DatabaseTests<TDatabase>
    where TDatabase : class, IDatabase, new()
{
    private TDatabase _database = null!;

    protected FakeTimeProvider Clock { get; private set; } = null!;

    [SetUp]
    public async Task StartDatabaseAsync()
    {
        _database = new TDatabase();
        await _database.StartAsync();
        Clock = new FakeTimeProvider();
    }

    [TearDown]
    public async Task StopDatabaseAsync() => await _database.DisposeAsync();

    protected Task<Node> StartNodeAsync() => StartNodeAsync(static _ => { });

    protected Task<Node> StartNodeAsync(Action<SubscriptionsBuilder> subscribe) => Node.StartAsync(_database, Clock, subscribe);
}
