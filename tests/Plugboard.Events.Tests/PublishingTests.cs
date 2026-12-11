using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

[TestFixture(typeof(SqliteDatabase))]
[TestFixture(typeof(SqlServerDatabase))]
[TestFixture(typeof(PostgresDatabase))]
internal sealed class PublishingTests<TDatabase> : DatabaseTests<TDatabase>
    where TDatabase : class, IDatabase, new()
{
    private const string Confirmation = "send-confirmation";
    private const string Invoice = "send-invoice";

    [Test]
    public async Task SaveChanges_WithEventPublishedOnEntity_ShouldRunSubscribedHandler()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        OrderPlaced placed = await handled.NextAsync();
        Assert.That(placed.OrderId, Is.EqualTo(1));
    }

    [Test]
    public async Task SaveChanges_WithTwoDurableSubscriptions_ShouldStoreDeliveryForEach()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events =>
        {
            events.Subscribe(Confirmation, handled.NeverFinishAsync);
            events.Subscribe(Invoice, handled.NeverFinishAsync);
        });

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(queue.Select(static delivery => delivery.Subscription), Is.EquivalentTo([Confirmation, Invoice]));
    }

    [Test]
    public async Task SaveChanges_WhenSaveFails_ShouldNotStoreDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));
        await node.StoreOrderWithoutEventAsync(id: 1);

        // Act
        async Task PlaceSameOrderAsync() => await node.PlaceOrderAsync(id: 1);

        // Assert
        Assert.That(PlaceSameOrderAsync, Throws.InstanceOf<DbUpdateException>());
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(queue, Is.Empty);
    }

    [Test]
    public async Task Commit_WithEventSavedInTransaction_ShouldRunSubscribedHandler()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));
        await using ShopContext context = node.CreateContext();
        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync();
        context.Orders.Add(Order.Place(id: 1));
        await context.SaveChangesAsync();

        // Act
        await transaction.CommitAsync();

        // Assert
        OrderPlaced placed = await handled.NextAsync();
        Assert.That(placed.OrderId, Is.EqualTo(1));
    }

    [Test]
    public async Task Rollback_WithEventSavedInTransaction_ShouldNotStoreDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));
        await using ShopContext context = node.CreateContext();
        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync();
        context.Orders.Add(Order.Place(id: 1));
        await context.SaveChangesAsync();

        // Act
        await transaction.RollbackAsync();

        // Assert
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(queue, Is.Empty);
    }

    [Test]
    public async Task Publish_WithDurableSubscription_ShouldStoreDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));

        // Act
        await node.PublishAsync(new OrderPlaced(OrderId: 1));

        // Assert
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(queue.Single().Subscription, Is.EqualTo(Confirmation));
    }
}
