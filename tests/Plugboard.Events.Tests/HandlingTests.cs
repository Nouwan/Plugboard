using NUnit.Framework;

namespace Plugboard.Events.Tests;

[TestFixture(typeof(SqliteDatabase))]
[TestFixture(typeof(SqlServerDatabase))]
[TestFixture(typeof(PostgresDatabase))]
internal sealed class HandlingTests<TDatabase> : DatabaseTests<TDatabase>
    where TDatabase : class, IDatabase, new()
{
    private const string Confirmation = "send-confirmation";

    private static TimeSpan FirstRetryDelay => TimeSpan.FromMinutes(1);
    private static TimeSpan ShortDuration => TimeSpan.FromMilliseconds(50);

    private static bool IsPostponed(IReadOnlyList<EventDelivery> queue) => queue.Any(static delivery => delivery.NotBefore is not null);
    private static bool IsEmpty(IReadOnlyList<EventDelivery> queue) => queue.Count == 0;
    private static bool HasOne(IReadOnlyList<DeadLetter> deadLetters) => deadLetters.Count == 1;

    [Test]
    public async Task SaveChanges_WithSucceedingHandler_ShouldDeleteDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.RecordAsync));

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        await handled.NextAsync();
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(node.QueueAsync, IsEmpty);
        Assert.That(queue, Is.Empty);
    }

    [Test]
    public async Task SaveChanges_WithFailingHandler_ShouldPostponeDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.FailAsync));

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(node.QueueAsync, IsPostponed);
        Assert.That(queue.Single().NotBefore, Is.EqualTo(Clock.GetUtcNow() + FirstRetryDelay));
    }

    [Test]
    public async Task SaveChanges_WithHandlerExceedingMaxDuration_ShouldPostponeDelivery()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events
            .Subscribe(Confirmation, handled.NeverFinishAsync)
            .WithMaxDuration(ShortDuration));

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        IReadOnlyList<EventDelivery> queue = await Eventually.ReadAsync(node.QueueAsync, IsPostponed);
        Assert.That(queue.Single().NotBefore, Is.EqualTo(Clock.GetUtcNow() + FirstRetryDelay));
    }

    [Test]
    public async Task SaveChanges_WithHandlerFailingOnLastAttempt_ShouldMoveDeliveryToDeadLetters()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events
            .Subscribe(Confirmation, handled.FailAsync)
            .WithMaxAttempts(1));

        // Act
        await node.PlaceOrderAsync(id: 1);

        // Assert
        IReadOnlyList<DeadLetter> deadLetters = await Eventually.ReadAsync(node.DeadLettersAsync, HasOne);
        IReadOnlyList<EventDelivery> queue = await node.QueueAsync();
        Assert.That(deadLetters.Single().Subscription, Is.EqualTo(Confirmation));
        Assert.That(queue, Is.Empty);
    }

    [Test]
    public async Task PostponedCheck_WhenRetryIsDue_ShouldRunHandlerAgain()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events.Subscribe(Confirmation, handled.FailAsync));
        await node.PlaceOrderAsync(id: 1);
        await handled.NextAsync();
        await Eventually.ReadAsync(node.QueueAsync, IsPostponed);
        Clock.Advance(FirstRetryDelay);

        // Act
        await node.PublishAsync(new PostponedCheckDue());

        // Assert
        OrderPlaced placedAgain = await handled.NextAsync();
        Assert.That(placedAgain.OrderId, Is.EqualTo(1));
    }

    [Test]
    public async Task RetryDeadLetter_WithUnclaimedCheck_ShouldRunHandlerAgain()
    {
        // Arrange
        var handled = new Handled<OrderPlaced>();
        await using Node node = await StartNodeAsync(events => events
            .Subscribe(Confirmation, handled.FailAsync)
            .WithMaxAttempts(1));
        await node.PlaceOrderAsync(id: 1);
        await handled.NextAsync();
        IReadOnlyList<DeadLetter> deadLetters = await Eventually.ReadAsync(node.DeadLettersAsync, HasOne);

        // Act
        await node.RetryAsync(deadLetters.Single());
        await node.PublishAsync(new UnclaimedCheckDue());

        // Assert
        OrderPlaced placedAgain = await handled.NextAsync();
        Assert.That(placedAgain.OrderId, Is.EqualTo(1));
    }
}
