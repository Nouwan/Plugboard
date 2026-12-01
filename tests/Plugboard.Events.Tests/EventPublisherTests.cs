using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

/// <summary>Publishing through an IPublishingContext or an entity's outbox: stored with SaveChanges, handed to the channel once committed.</summary>
[TestFixture]
internal sealed class EventPublisherTests
{
    private static readonly Action<SubscriptionBuilder> TwoSubscriptions = builder =>
    {
        SubscriptionServices.Register<OrderPlaced>(builder, "send-confirmation", (orderPlaced, ctx, sp, ct) => Task.CompletedTask);
        SubscriptionServices.Register<OrderPlaced>(builder, "audit", (orderPlaced, ctx, sp, ct) => Task.CompletedTask);
    };

    [Test]
    public async Task SaveChanges_WithAnEntityThatPublishedAnEvent_ShouldStoreEventAndOneDeliveryPerSubscriptionAndPublishThem()
    {
        using var db = new SqliteFixture(TwoSubscriptions);
        var order = new Order { Id = 1 };

        await using (ShopContext context = db.CreateContext())
        {
            order.Place();
            context.Orders.Add(order);
            await context.SaveChangesAsync();
        }

        await using ShopContext check = db.CreateContext();
        EventEnvelope envelope = await check.Events.SingleAsync();
        List<DeliveryQueueItem> queue = await check.DeliveryQueue.OrderBy(delivery => delivery.Subscription).ToListAsync();

        Assert.That((envelope.Name, envelope.Payload), Is.EqualTo(("order.placed", """{"OrderId":1}""")));
        Assert.That(queue.Select(delivery => (delivery.EventId, delivery.Subscription, delivery.LockedBy, delivery.Attempts)), Is.EqualTo(new[]
        {
            (envelope.Id, "audit", (NodeId?)NodeId.Current, 1),
            (envelope.Id, "send-confirmation", (NodeId?)NodeId.Current, 1),
        }), "born reserved for this host's workers, which counts as the first attempt");
        Assert.That(db.Published().Select(delivery => (delivery.Subscription, delivery.Event.Id)), Is.EquivalentTo([("audit", envelope.Id), ("send-confirmation", envelope.Id)]));
    }

    [Test]
    public async Task SaveChanges_WithOnlyAPublishedEvent_ShouldStoreAndPublishIt()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using (ShopContext context = db.CreateContext())
        {
            // A service that changed something elsewhere publishes and saves the context itself.
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
        }

        await using ShopContext check = db.CreateContext();
        Assert.That(await check.DeliveryQueue.CountAsync(), Is.EqualTo(2));
        Assert.That(db.Published().Select(delivery => delivery.Event.Payload), Is.EquivalentTo(["""{"OrderId":1}""", """{"OrderId":1}"""]));
    }

    [Test]
    public void Registration_ShouldResolveTheHostedServicesAndMapAndAttachEveryEventContextOnce()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(NullLoggerFactory.Instance).AddLogging()
            .AddDbContextFactory<ShopContext>(options => options.UseSqlite(connection))
            .AddDbContextFactory<BillingPublishingContext>(options => options.UseSqlite(connection))
            .AddEventContext<ShopContext>()    // what the generated registration does for every IPublishingContext in a module, in any order
            .AddPlugboardEvents<ShopContext>()
            .AddEventContext<BillingPublishingContext>()
            .BuildServiceProvider(validateScopes: true);

        using ShopContext shop = services.GetRequiredService<IDbContextFactory<ShopContext>>().CreateDbContext();
        using BillingPublishingContext billingPublishing = services.GetRequiredService<IDbContextFactory<BillingPublishingContext>>().CreateDbContext();

        Assert.That(services.GetServices<IHostedService>().Select(service => service.GetType().GetGenericTypeDefinition()),
            Is.EqualTo([typeof(NodeHeartbeatService<>), typeof(DeliveryQueueProcessor<>), typeof(DeliveryQueueSweeper<>)]));
        Assert.That(Interceptors(shop).OfType<PublishingContextInterceptor>().Count(), Is.EqualTo(1));
        Assert.That(Interceptors(billingPublishing).OfType<PublishingContextInterceptor>().Count(), Is.EqualTo(1));
        Assert.That(shop.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(DeliveryQueueItem))!.IsTableExcludedFromMigrations(), Is.False, "the context that owns the tables migrates them");
        Assert.That(billingPublishing.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(DeliveryQueueItem))!.IsTableExcludedFromMigrations(), Is.True, "every other context maps them without migrating");
    }

    private static IEnumerable<IInterceptor> Interceptors(DbContext context) =>
        context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.Interceptors ?? [];

    [Test]
    public async Task SaveChanges_InsideYourOwnTransaction_ShouldPublishWhenItCommits()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using ShopContext context = db.CreateContext();
        await using (IDbContextTransaction transaction = await context.Database.BeginTransactionAsync())
        {
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
            context.Publish(new OrderPlaced(2));
            await context.SaveChangesAsync();
            Assert.That(db.Published(), Is.Empty, "nothing is committed yet");

            await transaction.CommitAsync();
        }

        Assert.That(db.Published().Select(delivery => delivery.Event.Payload), Is.EquivalentTo(["""{"OrderId":1}""", """{"OrderId":1}""", """{"OrderId":2}""", """{"OrderId":2}"""]));
    }

    [Test]
    public async Task SaveChanges_InsideYourOwnTransactionThatRollsBack_ShouldPublishNothingOfIt()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using ShopContext context = db.CreateContext();
        await using (IDbContextTransaction transaction = await context.Database.BeginTransactionAsync())
        {
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        context.ChangeTracker.Clear();
        context.Publish(new OrderPlaced(2));
        await context.SaveChangesAsync();

        Assert.That(db.Published().Select(delivery => delivery.Event.Payload), Is.EquivalentTo(["""{"OrderId":2}""", """{"OrderId":2}"""]));
    }

    [Test]
    public void SaveChanges_InsideYourOwnTransaction_Synchronously_ShouldPublishWhenItCommits()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        using ShopContext context = db.CreateContext();
        using (IDbContextTransaction transaction = context.Database.BeginTransaction())
        {
            context.Publish(new OrderPlaced(1));
            context.SaveChanges();
            Assert.That(db.Published(), Is.Empty);
            transaction.Commit();
        }

        Assert.That(db.Published(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task SaveChanges_InsideATransactionLeftOpenOnAPooledContext_ShouldNotPublishOnTheNextLease()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using ServiceProvider services = PooledServices(connection);
        var queue = services.GetRequiredService<NodeQueue>();

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await context.Database.EnsureCreatedAsync();
            await context.Database.BeginTransactionAsync();
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
        }

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await using IDbContextTransaction next = await context.Database.BeginTransactionAsync();
            context.Publish(new OrderPlaced(2));
            await context.SaveChangesAsync();
            await next.CommitAsync();
        }

        Assert.That(queue.Drain().Select(delivery => delivery.Event.Payload), Is.EqualTo(["""{"OrderId":2}"""]));
    }

    [Test]
    public async Task SaveChanges_OnAPooledContext_ShouldPublishWhatEachLeaseSaved()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using ServiceProvider services = new ServiceCollection()
            .AddDbContextPool<ShopContext>(options => options.UseSqlite(connection))
            .AddPlugboardEvents<ShopContext>()
            .AddEventContext<ShopContext>()
            .AddSubscriptions(builder => SubscriptionServices.Register<OrderPlaced>(builder, "send-confirmation", (orderPlaced, ctx, sp, ct) => Task.CompletedTask))
            .BuildServiceProvider(validateScopes: true);
        var queue = services.GetRequiredService<NodeQueue>();

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await context.Database.EnsureCreatedAsync();
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
        }

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.Publish(new OrderPlaced(2));
            await context.SaveChangesAsync();
        }

        Assert.That((await queue.TakeAsync()).Event.Payload, Is.EqualTo("""{"OrderId":1}"""));
        Assert.That((await queue.TakeAsync()).Event.Payload, Is.EqualTo("""{"OrderId":2}"""));
        Assert.That(queue.Drain(), Is.Empty);
    }

    [Test]
    public void Publish_WithTypeNotMarkedAsEvent_ShouldThrow()
    {
        using var db = new SqliteFixture(TwoSubscriptions);
        using ShopContext context = db.CreateContext();

        Assert.That(() => context.Publish(new Order()), Throws.ArgumentException.With.Message.Contains("[Event]"));
    }

    [Test]
    public void Publish_OnAnOutboxWithTypeNotMarkedAsEvent_ShouldThrow()
    {
        var order = new Order();

        Assert.That(() => order.Events.Publish(new Order()), Throws.ArgumentException.With.Message.Contains("[Event]"));
    }

    [Test]
    public async Task SaveChanges_ThatFailsAndIsRetried_WithAnEntityOutbox_ShouldStoreAndPublishOnce()
    {
        using var db = new SqliteFixture(TwoSubscriptions);
        var order = new Order { Id = 1 };
        order.Place();

        await using ShopContext context = db.CreateContext();
        context.Orders.Add(order);
        db.Outage.Unavailable = true;
        Assert.That(() => context.SaveChangesAsync(), Throws.Exception);

        db.Outage.Unavailable = false;
        await context.SaveChangesAsync();

        await using ShopContext check = db.CreateContext();
        Assert.That(await check.Events.CountAsync(), Is.EqualTo(1));
        Assert.That(await check.DeliveryQueue.CountAsync(), Is.EqualTo(2));
        Assert.That(db.Published(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task SaveChanges_WithAnEntityRaisingAfterItWasSaved_ShouldStoreTheNewEventsOnly()
    {
        using var db = new SqliteFixture(TwoSubscriptions);
        var order = new Order { Id = 1 };

        await using ShopContext context = db.CreateContext();
        order.Place();
        context.Orders.Add(order);
        await context.SaveChangesAsync();
        order.Place();
        await context.SaveChangesAsync();

        await using ShopContext check = db.CreateContext();
        Assert.That(await check.Events.CountAsync(), Is.EqualTo(2));
        Assert.That(db.Published(), Has.Count.EqualTo(4));
    }

    [Test]
    public async Task SaveChanges_Twice_ShouldPublishEachDeliveryOnce()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using ShopContext context = db.CreateContext();
        context.Publish(new OrderPlaced(1));
        await context.SaveChangesAsync();
        context.Publish(new OrderPlaced(2));
        await context.SaveChangesAsync();

        Assert.That(db.Published().Select(delivery => delivery.Event.Payload), Is.EquivalentTo(["""{"OrderId":1}""", """{"OrderId":1}""", """{"OrderId":2}""", """{"OrderId":2}"""]));
    }

    [Test]
    public async Task SaveChanges_ThatFailsAndIsRetried_ShouldStoreAndPublishOnce()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using ShopContext context = db.CreateContext();
        context.Orders.Add(new Order { Id = 1 });
        context.Publish(new OrderPlaced(1));
        db.Outage.Unavailable = true;
        Assert.That(() => context.SaveChangesAsync(), Throws.Exception);
        Assert.That(db.Published(), Is.Empty);

        db.Outage.Unavailable = false;
        await context.SaveChangesAsync();

        await using ShopContext check = db.CreateContext();
        Assert.That(await check.DeliveryQueue.CountAsync(), Is.EqualTo(2));
        Assert.That(db.Published(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task SaveChanges_AfterATransactionWasDisposedWithoutCommit_ShouldPublishNothingOfIt()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using ShopContext context = db.CreateContext();
        await using (await context.Database.BeginTransactionAsync())
        {
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
        }

        context.Publish(new OrderPlaced(2));
        await context.SaveChangesAsync();

        Assert.That(db.Published().Select(delivery => delivery.Event.Payload), Is.EquivalentTo(["""{"OrderId":2}""", """{"OrderId":2}"""]));
    }

    [Test]
    public async Task SaveChanges_AfterAFailedSaveWasDiscardedOnAPooledContext_ShouldPublishNothingOfIt()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var outage = new Outage();
        await using ServiceProvider services = PooledServices(connection, outage);
        var queue = services.GetRequiredService<NodeQueue>();

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await context.Database.EnsureCreatedAsync();
            context.Publish(new OrderPlaced(1));
            outage.Unavailable = true;
            Assert.That(() => context.SaveChangesAsync(), Throws.Exception);
            outage.Unavailable = false;
        }

        using (IServiceScope scope = services.CreateScope())
        {
            ShopContext context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.Orders.Add(new Order { Id = 2 });
            await context.SaveChangesAsync();
        }

        Assert.That(queue.Drain(), Is.Empty);
    }

    private static ServiceProvider PooledServices(SqliteConnection connection, Outage? outage = null) =>
        new ServiceCollection()
            .AddDbContextPool<ShopContext>(options => options.UseSqlite(connection).AddInterceptors(outage ?? new Outage()))
            .AddPlugboardEvents<ShopContext>()
            .AddEventContext<ShopContext>()
            .AddSubscriptions(builder => SubscriptionServices.Register<OrderPlaced>(builder, "send-confirmation", (orderPlaced, ctx, sp, ct) => Task.CompletedTask))
            .BuildServiceProvider(validateScopes: true);

    [Test]
    public void SaveChanges_Synchronously_ShouldPublishToo()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        using ShopContext context = db.CreateContext();
        context.Publish(new OrderPlaced(1));
        context.SaveChanges();

        Assert.That(db.Published(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task SaveChanges_WithoutSubscriptions_ShouldStoreTheEventWithoutDeliveries()
    {
        using var db = new SqliteFixture();

        await using (ShopContext context = db.CreateContext())
        {
            context.Publish(new OrderPlaced(1));
            await context.SaveChangesAsync();
        }

        await using ShopContext check = db.CreateContext();
        Assert.That(await check.Events.CountAsync(), Is.EqualTo(1));
        Assert.That(await check.DeliveryQueue.CountAsync(), Is.Zero);
        Assert.That(db.Published(), Is.Empty);
    }

    [Test]
    public async Task SaveChanges_OnAnotherModulesContext_ShouldStoreTheEventWithThatModulesChanges()
    {
        using var db = new SqliteFixture(builder => SubscriptionServices.Register<InvoiceIssued>(builder, "book-invoice", (invoiceIssued, ctx, sp, ct) => Task.CompletedTask));
        var invoice = new Invoice { Id = 1 };

        await using (BillingPublishingContext billingPublishing = db.CreateBillingContext())
        {
            Assert.That(billingPublishing.GetService<IDesignTimeModel>().Model.GetEntityTypes().Where(entityType => entityType.ClrType != typeof(Invoice)).All(entityType => entityType.IsTableExcludedFromMigrations()), Is.True);
            billingPublishing.Publish(new InvoiceIssued(invoice.Id));
            billingPublishing.Invoices.Add(invoice);
            await billingPublishing.SaveChangesAsync();
        }

        await using ShopContext check = db.CreateContext();
        DeliveryQueueItem row = await check.DeliveryQueue.SingleAsync();
        Assert.That((row.Subscription, row.LockedBy), Is.EqualTo(("book-invoice", (NodeId?)NodeId.Current)));
        Assert.That(db.Published().Single().Event.Name, Is.EqualTo("invoice.issued"));
    }

    [Test]
    public async Task SaveChanges_WhenTheChannelIsFull_ShouldWaitForRoomInsteadOfDropping()
    {
        using var db = new SqliteFixture(TwoSubscriptions, static options => options.ChannelCapacity = 1);
        await db.Queue.EnqueueAsync(DeliveryQueueItem.Create(EventEnvelope.Create(new OrderPlaced(0)), "filler", NodeId.Current, DateTimeOffset.UtcNow), CancellationToken.None);

        await using ShopContext context = db.CreateContext();
        context.Publish(new OrderPlaced(1));
        Task saving = context.SaveChangesAsync();

        await Task.Delay(100);
        Assert.That(saving.IsCompleted, Is.False, "two deliveries wait behind the filler");
        Assert.That((await db.Queue.TakeAsync()).Subscription, Is.EqualTo("filler"));
        await Task.Delay(100);
        Assert.That(saving.IsCompleted, Is.False, "the second delivery still waits");
        await db.Queue.TakeAsync();
        await saving.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(db.Published(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SaveChanges_OfRowsTheProcessorWrites_ShouldHandNothingOver()
    {
        using var db = new SqliteFixture(TwoSubscriptions);
        var envelope = EventEnvelope.Create(new OrderPlaced(1));

        await using (ShopContext seed = db.CreateSeedContext())
        {
            seed.Events.Add(envelope);
            await seed.SaveChangesAsync();
        }

        await using ShopContext context = db.CreateContext();
        context.Events.Attach(envelope);
        // A finished row moving to history and a failed one to the dead letters, both tracked with their stored event.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        context.DeliveryHistory.Add(DeliveryHistory.Create(DeliveryQueueItem.Create(envelope, "audit", NodeId.Current, now), now));
        context.DeadLetters.Add(DeadLetter.Create(DeliveryQueueItem.Create(envelope, "send-confirmation", NodeId.Current, now), "System.TimeoutException", now));
        await context.SaveChangesAsync();

        Assert.That(db.Published(), Is.Empty);
    }

    [Test]
    public async Task SaveChanges_WithQueueRowsAttachedOrLoaded_ShouldHandNothingOver()
    {
        using var db = new SqliteFixture(TwoSubscriptions);

        await using (ShopContext publishing = db.CreateContext())
        {
            publishing.Publish(new OrderPlaced(1));
            await publishing.SaveChangesAsync();
            db.Published();
        }

        await using ShopContext context = db.CreateContext();
        List<DeliveryQueueItem> loaded = await context.DeliveryQueue.Include(delivery => delivery.Event).ToListAsync();
        context.DeliveryQueue.Attach(DeliveryQueueItem.Create(loaded[0].Event, "attached", NodeId.Current, DateTimeOffset.UtcNow));
        context.Orders.Add(new Order { Id = 2 });
        await context.SaveChangesAsync();

        Assert.That(db.Published(), Is.Empty);
    }
}