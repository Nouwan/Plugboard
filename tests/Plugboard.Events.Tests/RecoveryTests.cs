using NUnit.Framework;

namespace Plugboard.Events.Tests;

[TestFixture(typeof(SqliteDatabase))]
[TestFixture(typeof(SqlServerDatabase))]
[TestFixture(typeof(PostgresDatabase))]
internal sealed class RecoveryTests<TDatabase> : DatabaseTests<TDatabase>
    where TDatabase : class, IDatabase, new()
{
    private const string Confirmation = "send-confirmation";

    private static TimeSpan NodeTimeout => new PlugboardEventsOptions().NodeTimeout;
    private static TimeSpan StaleDeliveryTimeout => new PlugboardEventsOptions().StaleDeliveryTimeout;
    private static TimeSpan OneSecond => TimeSpan.FromSeconds(1);

    private static bool IsReleased(EventDelivery delivery) => delivery.LockedBy is null;

    private static bool AllReleased(IReadOnlyList<EventDelivery> queue) => queue.All(IsReleased);

    private static bool HasOne(IReadOnlyList<QueueNode> nodes) => nodes.Count == 1;

    private static bool AnyReleased(IReadOnlyList<EventDelivery> queue) => queue.Any(IsReleased);

    [Test]
    public async Task Stop_WithUnhandledDelivery_ShouldReleaseIt()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));
        await node.PlaceOrderAsync(id: 1);
        await handled.NextAsync();

        // Act
        await node.StopAsync();

        // Assert
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(queue.Single().LockedBy, Is.Null);
    }

    [Test]
    public async Task UnclaimedCheck_WithReleasedDelivery_ShouldRunHandler()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        Node stopped = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));
        await stopped.PlaceOrderAsync(id: 1);
        await handled.NextAsync();
        await stopped.DisposeAsync();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));

        // Act
        await node.PublishAsync(new UnclaimedCheckDue());

        // Assert
        OrderPlaced placed = await handled.NextAsync();
        Assert.That(placed.OrderId, Is.EqualTo(1));
    }

    [Test]
    public async Task DeadHostCheck_WithCrashedNode_ShouldReleaseItsDeliveries()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        Node crashed = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));
        await crashed.PlaceOrderAsync(id: 1);
        await handled.NextAsync();
        await crashed.CrashAsync();
        Clock.Advance(NodeTimeout + OneSecond);
        await using Node survivor = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));

        // Act
        await survivor.PublishAsync(new DeadHostCheckDue());

        // Assert
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(survivor.QueueAsync, AllReleased);
        Assert.That(queue.Single().LockedBy, Is.Null);
    }

    [Test]
    public async Task DeadHostCheck_WithCrashedAndAliveNode_ShouldKeepDeliveriesOfAliveNode()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        Node crashed = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));
        await crashed.PlaceOrderAsync(id: 1);
        await handled.NextAsync();
        await crashed.CrashAsync();
        Clock.Advance(NodeTimeout);
        await using Node alive = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.NeverFinishAsync));
        await alive.PlaceOrderAsync(id: 2);
        await handled.NextAsync();
        Clock.Advance(OneSecond);

        // Act
        await alive.PublishAsync(new DeadHostCheckDue());

        // Assert
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(alive.QueueAsync, AnyReleased);
        Assert.That(queue.Select(static delivery => delivery.LockedBy), Is.EquivalentTo(new NodeId?[] { null, alive.Id }));
    }

    [Test]
    public async Task StaleCheck_WithDeliveryHeldButNotQueued_ShouldRunHandler()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));
        await node.HoldWithoutQueueingAsync(new OrderPlaced(OrderId: 1), Confirmation);
        Clock.Advance(StaleDeliveryTimeout + OneSecond);

        // Act
        await node.PublishAsync(new StaleCheckDue());

        // Assert
        OrderPlaced placed = await handled.NextAsync();
        Assert.That(placed.OrderId, Is.EqualTo(1));
    }

    [Test]
    public async Task Heartbeat_AfterNodeWasRemoved_ShouldRegisterNodeAgain()
    {
        // Arrange
        await using Node node = await StartNodeAsync();
        await node.RemoveFromNodesAsync();

        // Act
        await node.PublishAsync(new HeartbeatDue());

        // Assert
        IReadOnlyList<QueueNode> nodes = await Eventually.ReadAsync(node.NodesAsync, HasOne);
        Assert.That(nodes.Single().Id, Is.EqualTo(node.Id));
    }

    [Test]
    public async Task StaleCheck_WithDeliveryLockedByUnknownNode_ShouldReleaseIt()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node stopped = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));
        await stopped.StopAsync();
        await stopped.PlaceOrderAsync(id: 1);
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));

        // Act
        await node.PublishAsync(new StaleCheckDue());

        // Assert
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(node.QueueAsync, AllReleased);
        Assert.That(queue.Single().LockedBy, Is.Null);
    }
}
