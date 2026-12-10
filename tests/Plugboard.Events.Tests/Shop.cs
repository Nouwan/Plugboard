using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events.Tests;

internal sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options), IEventStoreContext, IPublishingContext
{
    public DbSet<Order> Orders => Set<Order>();

    public DbSet<EventDelivery> EventQueue => Set<EventDelivery>();

    public DbSet<DeadLetter> DeadLetters => Set<DeadLetter>();

    public DbSet<QueueNode> QueueNodes => Set<QueueNode>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Order>().Property(order => order.Id).ValueGeneratedNever();
}

internal sealed class Order : IHaveEventOutbox
{
    public int Id { get; init; }

    public EventOutbox Events { get; } = new();

    public static Order Place(int id)
    {
        var order = new Order { Id = id };
        order.Events.Publish(new OrderPlaced(id));
        return order;
    }
}

[Event("order.placed")]
internal sealed record OrderPlaced(int OrderId);
