using NUnit.Framework;

namespace Plugboard.Events.Tests;

[TestFixture(typeof(SqliteDatabase))]
[TestFixture(typeof(SqlServerDatabase))]
[TestFixture(typeof(PostgresDatabase))]
internal sealed class HandlingTests<TDatabase>
    where TDatabase : class, IDatabase, new()
{
    private const string Confirmation = "send-confirmation";

    private TDatabase _database = null!;

    [SetUp]
    public async Task StartDatabaseAsync()
    {
        _database = new TDatabase();
        await _database.StartAsync();
    }

    [TearDown]
    public async Task StopDatabaseAsync() => await _database.DisposeAsync();

    [Test]
    public async Task SaveChanges_WithSucceedingHandler_ShouldDeleteDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await Node.StartAsync(_database, events => events.Subscribe(Confirmation, (OrderPlaced placed) => handled.RecordAsync(placed)));
        await using ShopContext context = node.CreateContext();
        context.Orders.Add(Order.Place(id: 1));

        // Act
        await context.SaveChangesAsync();

        // Assert
        await handled.NextAsync();
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(node.QueueAsync, static queue => queue.Count == 0);
        Assert.That(queue, Is.Empty);
    }
}
