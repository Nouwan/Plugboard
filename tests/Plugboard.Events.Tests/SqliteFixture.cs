using Microsoft.Data.Sqlite;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

internal sealed class SqliteFixture : IDisposable
{
    private readonly string _database = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;

    public SqliteFixture(Action<SubscriptionBuilder>? subscribe = null, Action<PlugboardEventsOptions>? configure = null, TimeProvider? time = null)
    {
        _connection = new SqliteConnection(_database);
        _connection.Open();
        TimeProvider clock = time ?? TimeProvider.System;

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(clock)
            .AddDbContextFactory<ShopContext>(options => options.UseSqlite(_database).AddInterceptors(Outage, AfterRead))
            .AddDbContextFactory<BillingPublishingContext>(options => options.UseSqlite(_database))
            .AddPlugboardEvents<ShopContext>(configure)
            .AddEventContext<ShopContext>()
            .AddEventContext<BillingPublishingContext>()
            .AddSubscriptions(subscribe ?? (static _ => { }))
            .BuildServiceProvider();

        using ShopContext context = CreateContext();
        context.Database.EnsureCreated();

        using BillingPublishingContext billingPublishing = CreateBillingContext();
        billingPublishing.GetService<IRelationalDatabaseCreator>().CreateTables();
    }

    public AfterReadHook AfterRead { get; } = new();

    public Outage Outage { get; } = new();

    public NodeQueue Queue => _services.GetRequiredService<NodeQueue>();

    public PlugboardEventsOptions Options => _services.GetRequiredService<IOptions<PlugboardEventsOptions>>().Value;

    public IReadOnlyList<IHostedService> HostedServices => _services.GetServices<IHostedService>().ToArray();

    public ShopContext CreateContext() => _services.GetRequiredService<IDbContextFactory<ShopContext>>().CreateDbContext();

    public BillingPublishingContext CreateBillingContext() => _services.GetRequiredService<IDbContextFactory<BillingPublishingContext>>().CreateDbContext();

    public ShopContext CreateSeedContext() => new(new DbContextOptionsBuilder<ShopContext>().UseSqlite(_database).Options);

    public IReadOnlyList<DeliveryQueueItem> Published() => Queue.Drain();

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }
}

/// <summary>The context that owns the event tables, and publishes too.</summary>
internal sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options), IEventStoreContext, IPublishingContext
{
    public DbSet<Order> Orders => Set<Order>();

    public DbSet<EventEnvelope> Events => Set<EventEnvelope>();

    public DbSet<DeliveryQueueItem> DeliveryQueue => Set<DeliveryQueueItem>();

    public DbSet<DeliveryQueueItem> Deliveries => Set<DeliveryQueueItem>();

    public DbSet<DeliveryHistory> DeliveryHistory => Set<DeliveryHistory>();

    public DbSet<DeadLetter> DeadLetters => Set<DeadLetter>();

    public DbSet<DeliveryNode> DeliveryNodes => Set<DeliveryNode>();

    public EventOutbox Outbox { get; } = new();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>().HasKey(order => order.Id);
        modelBuilder.StoreDateTimeOffsetAsNumber();
    }
}

/// <summary>Another module's context: it publishes, so it maps the events and the queue.</summary>
internal sealed class BillingPublishingContext(DbContextOptions<BillingPublishingContext> options) : DbContext(options), IPublishingContext
{
    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<EventEnvelope> Events => Set<EventEnvelope>();

    public DbSet<DeliveryQueueItem> Deliveries => Set<DeliveryQueueItem>();

    public EventOutbox Outbox { get; } = new();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>().HasKey(invoice => invoice.Id);
        modelBuilder.StoreDateTimeOffsetAsNumber();
    }
}

internal static class NodeQueueExtensions
{
    public static async Task<DeliveryQueueItem> TakeAsync(this NodeQueue queue)
    {
        await foreach (DeliveryQueueItem delivery in queue.DeliverAsync(CancellationToken.None))
        {
            return delivery;
        }

        throw new InvalidOperationException("The queue ended.");
    }

    public static IReadOnlyList<DeliveryQueueItem> Drain(this NodeQueue queue)
    {
        var offered = new List<DeliveryQueueItem>();
        using var stop = new CancellationTokenSource();
        IAsyncEnumerator<DeliveryQueueItem> reader = queue.DeliverAsync(stop.Token).GetAsyncEnumerator(stop.Token);

        while (true)
        {
            ValueTask<bool> next = reader.MoveNextAsync();

            if (!next.IsCompleted)
            {
                stop.Cancel();
                Assert.That(async () => await next, Throws.InstanceOf<OperationCanceledException>());
                return offered;
            }

            if (!next.Result)
            {
                return offered;
            }

            offered.Add(reader.Current);
        }
    }
}

internal static class SqliteModelExtensions
{
    private static readonly ValueConverter<DateTimeOffset, long> AsNumber = new(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));

    /// <summary>
    /// SQLite has no DateTimeOffset; stored as a UTC number so the store's comparisons translate and stamps round-trip
    /// exactly. Test-only; SQL Server and PostgreSQL compare the type natively.
    /// </summary>
    public static void StoreDateTimeOffsetAsNumber(this ModelBuilder modelBuilder)
    {
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entityType => entityType.GetProperties()))
        {
            if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
            {
                property.SetValueConverter(AsNumber);
            }
        }
    }
}

internal sealed class Invoice
{
    public int Id { get; set; }
}

[Event("invoice.issued")]
internal sealed record InvoiceIssued(int InvoiceId);

/// <summary>An entity raising its own events; stored with whichever save includes it.</summary>
internal sealed class Order : IHaveEventOutbox
{
    public int Id { get; set; }

    public string Customer { get; set; } = "";

    public EventOutbox Events { get; } = new();

    public void Place()
    {
        Customer = "placed";
        Events.Publish(new OrderPlaced(Id));
    }
}

[Event("order.placed")]
internal sealed record OrderPlaced(int OrderId);

internal sealed class Outage : DbCommandInterceptor
{
    private int _failed;

    public bool Unavailable { get; set; }

    public int Failed => Volatile.Read(ref _failed);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) => Check(result);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Check(result));

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) => Check(result);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Check(result));

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) => Check(result);

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Check(result));

    private T Check<T>(T result)
    {
        if (!Unavailable)
        {
            return result;
        }

        Interlocked.Increment(ref _failed);
        throw new OutageException();
    }
}

internal sealed class OutageException() : DbException("The database is unavailable.");

internal sealed class AfterReadHook : DbCommandInterceptor
{
    public Func<Task>? Once { get; set; }

    public override async ValueTask<InterceptionResult> DataReaderClosingAsync(DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
    {
        if (Once is { } once && command.CommandText.Contains(EventTables.DeliveryQueue, StringComparison.Ordinal) && command.CommandText.Contains(EventTables.Events, StringComparison.Ordinal))
        {
            Once = null;
            await once();
        }

        return result;
    }
}