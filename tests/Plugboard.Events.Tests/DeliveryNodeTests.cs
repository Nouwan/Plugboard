using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using NUnit.Framework.Constraints;

namespace Plugboard.Events.Tests;

[TestFixture]
internal sealed class DeliveryNodeTests
{
    private const int PatienceInSeconds = 5;
    private const int PollEveryMilliseconds = 5;
    private const string Confirmation = "send-confirmation";

    private static readonly DateTimeOffset Start = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly NodeId OtherNode = new() { Value = "other-node" };

    [Test]
    public async Task Publish_WithSucceedingHandler_ShouldRunItOnceAndMoveTheDeliveryToHistory()
    {
        var handled = new ConcurrentQueue<(OrderPlaced Event, SubscriptionContext Context)>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, ctx, _, _) =>
        {
            handled.Enqueue((orderPlaced, ctx));
            return Task.CompletedTask;
        }));
        await node.StartAsync();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        IReadOnlyList<DeliveryHistory> history = await node.HistoryAsync();
        Assert.That(handled, Is.EqualTo([(new OrderPlaced(42), new SubscriptionContext(envelope.Id, envelope.OccurredAt, 1))]));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(history.Select(delivered => (delivered.EventId, delivered.Subscription, delivered.Attempts)), Is.EqualTo([(envelope.Id, Confirmation, 1)]));
        Assert.That(history[0].FinishedAt, Is.InRange(before, DateTimeOffset.UtcNow));
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Publish_WithThrowingHandler_ShouldKeepTheDeliveryForThisNodeUntilTheBackoffPassed()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation,
            (_, _, _, _) => throw new InvalidOperationException("mail server down")));
        await node.StartAsync();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));

        Assert.That(node.QueueAsync, Eventually(Has.One.Matches<DeliveryQueueItem>(delivery => delivery.NotBefore != null)));
        IReadOnlyList<DeliveryQueueItem> queue = await node.QueueAsync();
        Assert.That(queue.Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(envelope.Id, (NodeId?)NodeId.Current, 1)]));
        Assert.That(queue[0].UpdatedAt, Is.InRange(before, DateTimeOffset.UtcNow));
        Assert.That(queue[0].NotBefore, Is.EqualTo(queue[0].UpdatedAt.AddMinutes(1)));
        Assert.That(await node.HistoryAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Publish_WithTwoSubscriptions_ShouldTrackEachDeliveryOnItsOwn()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder =>
        {
            SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, _, _, _) => Task.CompletedTask);
            SubscriptionServices.Register<OrderPlaced>(builder, "audit", (_, _, _, _) => throw new InvalidOperationException("audit log down"));
        });
        await node.StartAsync();

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(node.QueueAsync, Eventually(Has.One.Matches<DeliveryQueueItem>(delivery => delivery.NotBefore != null)));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Subscription, history.Attempts)), Is.EqualTo([(envelope.Id, Confirmation, 1)]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.Subscription, delivery.Attempts)), Is.EqualTo([(envelope.Id, "audit", 1)]));
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Publish_WithHandlerRunningLongerThanItsMaxDuration_ShouldCancelItAndRetryLater()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation,
            (_, _, _, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct)).WithMaxDuration(TimeSpan.FromMilliseconds(50)));
        await node.StartAsync();

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));

        Assert.That(node.QueueAsync, Eventually(Has.One.Matches<DeliveryQueueItem>(delivery => delivery.NotBefore != null)));
        IReadOnlyList<DeliveryQueueItem> queue = await node.QueueAsync();
        Assert.That(queue.Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(envelope.Id, (NodeId?)NodeId.Current, 1)]));
        Assert.That(queue[0].NotBefore, Is.EqualTo(queue[0].UpdatedAt.AddMinutes(1)));
        Assert.That(await node.HistoryAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Publish_WithDatabaseUnavailableWhenTheOutcomeIsStored_ShouldKeepTryingToStoreItWithoutRunningTheHandlerAgain()
    {
        var time = new FakeTimeProvider(Start);
        int calls = 0;
        Node? running = null;
        await using var node = new Node(time, DefaultSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, _, _, _) =>
        {
            Interlocked.Increment(ref calls);
            running!.Db.Outage.Unavailable = true;
            return Task.CompletedTask;
        }));
        running = node;
        await node.StartAsync();

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        Assert.That(() => node.Db.Outage.Failed, Eventually(Is.GreaterThan(0)));
        node.Db.Outage.Unavailable = false;
        await AdvanceUntilAsync(time, TimeSpan.FromSeconds(1), async () => (await node.HistoryAsync()).Count == 1);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 1)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Publish_WithDeliveryTakenOverByAnotherNodeWhileTheHandlerRan_ShouldDropItsOutcomeAndKeepDelivering()
    {
        Node? running = null;
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, async (orderPlaced, _, _, ct) =>
        {
            if (orderPlaced.OrderId == 1)
            {
                await using ShopContext context = running!.Db.CreateSeedContext();
                await context.DeliveryQueue.ExecuteUpdateAsync(setters => setters
                    .SetProperty(delivery => delivery.LockedBy, (NodeId?)OtherNode)
                    .SetProperty(delivery => delivery.Attempts, 2), ct);
            }
        }));
        running = node;
        await node.SeedAsync(new DeliveryNode { Id = OtherNode, LastSeen = DateTimeOffset.UtcNow });
        await node.StartAsync();

        EventEnvelope takenOver = await node.PublishAsync(new OrderPlaced(1));
        Assert.That(node.QueueAsync, Eventually(Has.One.Matches<DeliveryQueueItem>(delivery => delivery.LockedBy == OtherNode)));
        EventEnvelope next = await node.PublishAsync(new OrderPlaced(2));

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([next.Id]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(takenOver.Id, (NodeId?)OtherNode, 2)]));
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithFailedDelivery_ShouldRunItAgainOnlyAfterTheBackoffPassed()
    {
        var time = new FakeTimeProvider(Start);
        var attempts = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        await using var node = new Node(time, DefaultSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue((ctx.Attempt, time.GetUtcNow()));
            return ctx.Attempt == 1 ? throw new InvalidOperationException("mail server down") : Task.CompletedTask;
        }));
        await node.StartAsync();

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        await AdvanceUntilAsync(time, node.Options.SweepInterval, async () => (await node.HistoryAsync()).Count == 1);

        Assert.That(attempts.Select(run => run.Attempt), Is.EqualTo([1, 2]));
        Assert.That(attempts.Last().At, Is.GreaterThanOrEqualTo(attempts.First().At.AddMinutes(1)));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 2)]));
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithHandlerFailingEveryAttempt_ShouldBackOffLongerAndDeadLetterOnTheLastAttempt()
    {
        var time = new FakeTimeProvider(Start);
        var attempts = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        await using var node = new Node(time, DefaultSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue((ctx.Attempt, time.GetUtcNow()));
            throw new InvalidOperationException("mail server down");
        }).WithMaxAttempts(3));
        await node.StartAsync();

        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        await AdvanceUntilAsync(time, node.Options.SweepInterval, async () => (await node.DeadLettersAsync()).Count == 1);

        (int Attempt, DateTimeOffset At)[] ran = attempts.ToArray();
        IReadOnlyList<DeadLetter> deadLetters = await node.DeadLettersAsync();
        Assert.That(ran.Select(run => run.Attempt), Is.EqualTo([1, 2, 3]));
        Assert.That(ran[1].At, Is.GreaterThanOrEqualTo(ran[0].At.AddMinutes(1)));
        Assert.That(ran[2].At, Is.GreaterThanOrEqualTo(ran[1].At.AddMinutes(2)));
        Assert.That(deadLetters.Select(deadLetter => (deadLetter.EventId, deadLetter.Subscription, deadLetter.Attempts, deadLetter.Error)),
            Is.EqualTo([(envelope.Id, Confirmation, 3, "System.InvalidOperationException: mail server down")]));
        Assert.That(deadLetters[0].FailedAt, Is.GreaterThanOrEqualTo(ran[2].At));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.HistoryAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithDeliveryOfANodeWithoutHeartbeat_ShouldRemoveTheNodeAndRunTheDelivery()
    {
        var attempts = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue(ctx.Attempt);
            return Task.CompletedTask;
        }));
        await node.SeedAsync(new DeliveryNode { Id = OtherNode, LastSeen = DateTimeOffset.UtcNow.AddDays(-2) });
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: OtherNode);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(attempts, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 2)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That((await node.NodesAsync()).Select(deliveryNode => deliveryNode.Id), Is.EqualTo([NodeId.Current]));
    }

    [Test]
    public async Task Sweep_WithDeliveryOfAnUnknownNode_ShouldRunIt()
    {
        var attempts = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue(ctx.Attempt);
            return Task.CompletedTask;
        }));
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: OtherNode);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(attempts, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 2)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithDeliveryOfALiveOtherNode_ShouldLeaveIt()
    {
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));
        await node.SeedAsync(new DeliveryNode { Id = OtherNode, LastSeen = DateTimeOffset.UtcNow });
        EventEnvelope ofOtherNode = await node.SeedAsync(new OrderPlaced(1), lockedBy: OtherNode);
        EventEnvelope free = await node.SeedAsync(new OrderPlaced(2), lockedBy: null);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(handled, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([free.Id]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(ofOtherNode.Id, (NodeId?)OtherNode, 1)]));
        Assert.That((await node.NodesAsync()).Select(deliveryNode => deliveryNode.Id), Is.EquivalentTo([NodeId.Current, OtherNode]));
    }

    [Test]
    public async Task Sweep_WithDueRetryOfANodeThatIsGone_ShouldRunIt()
    {
        var attempts = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue(ctx.Attempt);
            return Task.CompletedTask;
        }));
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: OtherNode, notBefore: DateTimeOffset.UtcNow.AddMinutes(-1));

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(attempts, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 2)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithRetryOfANodeThatIsGoneBeforeItsBackoffPassed_ShouldFreeItWithoutRunningIt()
    {
        var handled = new ConcurrentQueue<int>();
        DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddHours(1);
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));
        EventEnvelope waiting = await node.SeedAsync(new OrderPlaced(1), lockedBy: OtherNode, notBefore: notBefore);
        EventEnvelope free = await node.SeedAsync(new OrderPlaced(2), lockedBy: null);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(handled, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([free.Id]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts, delivery.NotBefore)),
            Is.EqualTo([(waiting.Id, (NodeId?)null, 1, (DateTimeOffset?)notBefore)]));
    }

    [Test]
    public async Task Sweep_WithDeliveryClaimedByAnotherNodeSinceItWasRead_ShouldLeaveItAndKeepSweeping()
    {
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));
        await node.SeedAsync(new DeliveryNode { Id = OtherNode, LastSeen = DateTimeOffset.UtcNow });
        EventEnvelope claimed = await node.SeedAsync(new OrderPlaced(1), lockedBy: NodeId.Current, notBefore: DateTimeOffset.UtcNow.AddMinutes(-1));
        EventEnvelope free = await node.SeedAsync(new OrderPlaced(2), lockedBy: null);
        node.Db.AfterRead.Once = async () =>
        {
            await using ShopContext context = node.Db.CreateSeedContext();
            await context.DeliveryQueue.Where(delivery => delivery.EventId == claimed.Id).ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.LockedBy, (NodeId?)OtherNode)
                .SetProperty(delivery => delivery.Attempts, 2)
                .SetProperty(delivery => delivery.NotBefore, (DateTimeOffset?)null));
        };

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(handled, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([free.Id]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(claimed.Id, (NodeId?)OtherNode, 2)]));
    }

    [Test]
    public async Task Sweep_WithStaleDeliveryThisNodeNoLongerHolds_ShouldRunItWithoutCountingAnAttempt()
    {
        var attempts = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, StaleAtOnce, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, ctx, _, _) =>
        {
            attempts.Enqueue(ctx.Attempt);
            return Task.CompletedTask;
        }));
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: NodeId.Current);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(attempts, Is.EqualTo([1]));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 1)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithStaleDeliveryThisNodeStillHolds_ShouldNotRunItAgain()
    {
        var handled = new ConcurrentQueue<int>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var node = new Node(TimeProvider.System, StaleAtOnce, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, async (orderPlaced, _, _, ct) =>
        {
            handled.Enqueue(orderPlaced.OrderId);

            if (orderPlaced.OrderId == 1)
            {
                await release.Task.WaitAsync(ct);
            }
        }));
        await node.StartAsync();

        EventEnvelope held = await node.PublishAsync(new OrderPlaced(1));
        Assert.That(() => handled.Count, Eventually(Is.EqualTo(1)));
        EventEnvelope free = await node.SeedAsync(new OrderPlaced(2), lockedBy: null);
        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));

        Assert.That(handled, Is.EqualTo([1, 2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([free.Id]));
        release.SetResult();
        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(2)));
        Assert.That(handled, Is.EqualTo([1, 2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EquivalentTo([held.Id, free.Id]));
    }

    [Test]
    public async Task Sweep_WithDeliveryThisNodeNoLongerHoldsThatIsNotStaleYet_ShouldLeaveIt()
    {
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));
        EventEnvelope recent = await node.SeedAsync(new OrderPlaced(1), lockedBy: NodeId.Current);
        EventEnvelope free = await node.SeedAsync(new OrderPlaced(2), lockedBy: null);

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(handled, Is.EqualTo([2]));
        Assert.That((await node.HistoryAsync()).Select(history => history.EventId), Is.EqualTo([free.Id]));
        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts)), Is.EqualTo([(recent.Id, (NodeId?)NodeId.Current, 1)]));
    }

    [Test]
    public async Task Sweep_WithMoreFreeDeliveriesThanOnePage_ShouldRunThemAll()
    {
        int[] orders = Enumerable.Range(1, (DeliveryQueueSweeper<ShopContext>.BatchSize * 2) + 2).ToArray();
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));

        foreach (int order in orders)
        {
            await node.SeedAsync(new OrderPlaced(order), lockedBy: null);
        }

        await node.StartAsync();

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(orders.Length)));
        Assert.That(handled, Is.EquivalentTo(orders));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithDeliveryForASubscriptionThisHostDoesNotHave_ShouldDeadLetterIt()
    {
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }));
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: null, subscription: "removed");

        await node.StartAsync();

        Assert.That(node.DeadLettersAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That((await node.DeadLettersAsync()).Select(deadLetter => (deadLetter.EventId, deadLetter.Subscription, deadLetter.Attempts, deadLetter.Error)),
            Is.EqualTo([(envelope.Id, "removed", 2, "No subscription named 'removed' is registered on this host.")]));
        Assert.That(handled, Is.Empty);
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.HistoryAsync(), Is.Empty);
    }

    [Test]
    public async Task Sweep_WithDeliveryThatUsedAllItsAttempts_ShouldDeadLetterItWithoutRunningIt()
    {
        var handled = new ConcurrentQueue<int>();
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (orderPlaced, _, _, _) =>
        {
            handled.Enqueue(orderPlaced.OrderId);
            return Task.CompletedTask;
        }).WithMaxAttempts(3));
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: null, attempts: 3);

        await node.StartAsync();

        Assert.That(node.DeadLettersAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That((await node.DeadLettersAsync()).Select(deadLetter => (deadLetter.EventId, deadLetter.Subscription, deadLetter.Attempts, deadLetter.Error)),
            Is.EqualTo([(envelope.Id, Confirmation, 4, "Attempt 4 is past the limit of 3.")]));
        Assert.That(handled, Is.Empty);
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.HistoryAsync(), Is.Empty);
    }

    [Test]
    public async Task RetryDeadLetter_WithDeadLetter_ShouldRunTheDeliveryAgain()
    {
        int calls = 0;
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation,
            (_, _, _, _) => Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException("mail server down") : Task.CompletedTask).WithMaxAttempts(1));
        await node.StartAsync();
        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        Assert.That(node.DeadLettersAsync, Eventually(Has.Count.EqualTo(1)));

        await using (ShopContext context = node.Db.CreateContext())
        {
            DeadLetter deadLetter = await context.DeadLetters.Include(letter => letter.Event).SingleAsync();
            await context.RetryDeadLetterAsync(deadLetter, CancellationToken.None);
        }

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That(calls, Is.EqualTo(2));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Subscription, history.Attempts)), Is.EqualTo([(envelope.Id, Confirmation, 1)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
    }

    [Test]
    public async Task Start_ShouldRegisterThisNode()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, _ => { });
        DateTimeOffset before = DateTimeOffset.UtcNow;

        await node.StartAsync();

        IReadOnlyList<DeliveryNode> nodes = await node.NodesAsync();
        Assert.That(nodes.Select(deliveryNode => deliveryNode.Id), Is.EqualTo([NodeId.Current]));
        Assert.That(nodes[0].LastSeen, Is.InRange(before, DateTimeOffset.UtcNow));
    }

    [Test]
    public async Task Heartbeat_WithRunningNode_ShouldKeepUpdatingLastSeen()
    {
        await using var node = new Node(TimeProvider.System, ShortHeartbeats, _ => { });
        await node.StartAsync();
        DateTimeOffset first = (await node.NodesAsync()).Single().LastSeen;

        Assert.That(async () => (await node.NodesAsync()).Single().LastSeen, Eventually(Is.GreaterThan(first)));
    }

    [Test]
    public async Task Heartbeat_WithNodeRemovedByAnotherNode_ShouldRegisterItAgain()
    {
        await using var node = new Node(TimeProvider.System, ShortHeartbeats, _ => { });
        await node.StartAsync();

        await using (ShopContext context = node.Db.CreateSeedContext())
        {
            await context.DeliveryNodes.ExecuteDeleteAsync();
        }

        Assert.That(async () => (await node.NodesAsync()).Select(deliveryNode => deliveryNode.Id), Eventually(Is.EqualTo(new[] { NodeId.Current })));
    }

    [Test]
    public async Task Sweep_WithDatabaseUnavailable_ShouldSweepAgainOnceItIsBack()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, _, _, _) => Task.CompletedTask));
        await node.StartAsync();

        node.Db.Outage.Unavailable = true;
        Assert.That(() => node.Db.Outage.Failed, Eventually(Is.GreaterThan(0)));
        node.Db.Outage.Unavailable = false;
        EventEnvelope envelope = await node.SeedAsync(new OrderPlaced(42), lockedBy: null);

        Assert.That(node.HistoryAsync, Eventually(Has.Count.EqualTo(1)));
        Assert.That((await node.HistoryAsync()).Select(history => (history.EventId, history.Attempts)), Is.EqualTo([(envelope.Id, 2)]));
        Assert.That(await node.QueueAsync(), Is.Empty);
    }

    [Test]
    public async Task Heartbeat_WithDatabaseUnavailable_ShouldBeatAgainOnceItIsBack()
    {
        await using var node = new Node(TimeProvider.System, ShortHeartbeats, _ => { });
        await node.StartAsync();

        node.Db.Outage.Unavailable = true;
        Assert.That(() => node.Db.Outage.Failed, Eventually(Is.GreaterThan(0)));
        node.Db.Outage.Unavailable = false;
        DateTimeOffset back = DateTimeOffset.UtcNow;

        Assert.That(async () => (await node.NodesAsync()).Single().LastSeen, Eventually(Is.GreaterThan(back)));
    }

    [Test]
    public async Task Stop_WithDeliveryWaitingForItsRetry_ShouldReleaseItAndRemoveTheNode()
    {
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation,
            (_, _, _, _) => throw new InvalidOperationException("mail server down")));
        await node.StartAsync();
        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        Assert.That(node.QueueAsync, Eventually(Has.One.Matches<DeliveryQueueItem>(delivery => delivery.NotBefore != null)));
        DateTimeOffset? notBefore = (await node.QueueAsync()).Single().NotBefore;

        await node.StopAsync();

        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts, delivery.NotBefore)),
            Is.EqualTo([(envelope.Id, (NodeId?)null, 1, notBefore)]));
        Assert.That(await node.NodesAsync(), Is.Empty);
    }

    [Test]
    public async Task Stop_WithHandlerStillRunning_ShouldCancelItAndReleaseTheDelivery()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var node = new Node(TimeProvider.System, ShortSweeps, builder => SubscriptionServices.Register<OrderPlaced>(builder, Confirmation, (_, _, _, ct) =>
        {
            started.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }));
        await node.StartAsync();
        EventEnvelope envelope = await node.PublishAsync(new OrderPlaced(42));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(PatienceInSeconds));

        await node.StopAsync();

        Assert.That((await node.QueueAsync()).Select(delivery => (delivery.EventId, delivery.LockedBy, delivery.Attempts, delivery.NotBefore)),
            Is.EqualTo([(envelope.Id, (NodeId?)null, 1, (DateTimeOffset?)null)]));
        Assert.That(await node.HistoryAsync(), Is.Empty);
        Assert.That(await node.DeadLettersAsync(), Is.Empty);
        Assert.That(await node.NodesAsync(), Is.Empty);
    }

    private static void ShortSweeps(PlugboardEventsOptions options)
    {
        options.SweepInterval = TimeSpan.FromMilliseconds(20);
        options.NodeTimeout = TimeSpan.FromDays(1);
    }

    private static void StaleAtOnce(PlugboardEventsOptions options)
    {
        ShortSweeps(options);
        options.StaleDeliveryTimeout = TimeSpan.FromMilliseconds(1);
    }

    private static void ShortHeartbeats(PlugboardEventsOptions options) => options.NodeTimeout = TimeSpan.FromMilliseconds(300);

    private static void DefaultSweeps(PlugboardEventsOptions options) => options.NodeTimeout = TimeSpan.FromDays(1);

    private static DelayedConstraint Eventually(Constraint constraint) =>
        constraint.After(PatienceInSeconds).Seconds.PollEvery(PollEveryMilliseconds).MilliSeconds;

    private static async Task AdvanceUntilAsync(FakeTimeProvider time, TimeSpan step, Func<Task<bool>> reached)
    {
        int steps = (PatienceInSeconds * 1000) / PollEveryMilliseconds;

        for (int taken = 0; taken < steps; taken++)
        {
            if (await reached())
            {
                return;
            }

            time.Advance(step);
            await Task.Delay(PollEveryMilliseconds);
        }

        Assert.Fail($"Not reached after advancing the clock {steps} times by {step}.");
    }

    private sealed class Node(TimeProvider time, Action<PlugboardEventsOptions> configure, Action<SubscriptionBuilder> subscribe) : IAsyncDisposable
    {
        private bool _running;

        public SqliteFixture Db { get; } = new(subscribe, configure, time);

        public PlugboardEventsOptions Options => Db.Options;

        public async Task StartAsync()
        {
            _running = true;

            foreach (IHostedService service in Db.HostedServices)
            {
                await service.StartAsync(CancellationToken.None);
            }
        }

        public async Task StopAsync()
        {
            _running = false;

            foreach (IHostedService service in Db.HostedServices.Reverse())
            {
                await service.StopAsync(CancellationToken.None);
            }
        }

        public async Task<EventEnvelope> PublishAsync<TEvent>(TEvent integrationEvent)
        {
            await using ShopContext context = Db.CreateContext();
            context.Publish(integrationEvent);
            await context.SaveChangesAsync();
            return context.Events.Local.Single();
        }

        public async Task<EventEnvelope> SeedAsync<TEvent>(TEvent integrationEvent, NodeId? lockedBy, int attempts = 1, DateTimeOffset? notBefore = null,
            string subscription = Confirmation)
        {
            var envelope = EventEnvelope.Create(integrationEvent);
            var delivery = DeliveryQueueItem.Create(envelope, subscription, lockedBy ?? NodeId.Current, DateTimeOffset.UtcNow);
            await using ShopContext context = Db.CreateSeedContext();
            context.DeliveryQueue.Add(delivery);
            await context.SaveChangesAsync();
            await context.DeliveryQueue.Where(queued => queued.Id == delivery.Id).ExecuteUpdateAsync(setters => setters
                .SetProperty(queued => queued.LockedBy, lockedBy)
                .SetProperty(queued => queued.Attempts, attempts)
                .SetProperty(queued => queued.NotBefore, notBefore));
            return envelope;
        }

        public async Task SeedAsync(DeliveryNode deliveryNode)
        {
            await using ShopContext context = Db.CreateSeedContext();
            context.DeliveryNodes.Add(deliveryNode);
            await context.SaveChangesAsync();
        }

        public async Task<IReadOnlyList<DeliveryQueueItem>> QueueAsync()
        {
            await using ShopContext context = Db.CreateSeedContext();
            return await context.DeliveryQueue.AsNoTracking().Include(delivery => delivery.Event).OrderBy(delivery => delivery.Id).ToListAsync();
        }

        public async Task<IReadOnlyList<DeliveryHistory>> HistoryAsync()
        {
            await using ShopContext context = Db.CreateSeedContext();
            return await context.DeliveryHistory.AsNoTracking().Include(history => history.Event).OrderBy(history => history.Id).ToListAsync();
        }

        public async Task<IReadOnlyList<DeadLetter>> DeadLettersAsync()
        {
            await using ShopContext context = Db.CreateSeedContext();
            return await context.DeadLetters.AsNoTracking().Include(deadLetter => deadLetter.Event).OrderBy(deadLetter => deadLetter.Id).ToListAsync();
        }

        public async Task<IReadOnlyList<DeliveryNode>> NodesAsync()
        {
            await using ShopContext context = Db.CreateSeedContext();
            return await context.DeliveryNodes.AsNoTracking().ToListAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_running)
            {
                await StopAsync();
            }

            foreach (BackgroundService service in Db.HostedServices.OfType<BackgroundService>())
            {
                if (service.ExecuteTask is { IsFaulted: true } failed)
                {
                    await failed;
                }
            }

            Db.Dispose();
        }
    }
}
