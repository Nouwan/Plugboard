using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

internal sealed class RegistrationTests
{
    [Test]
    public void AddPlugboardEvents_WhenAlreadyCalled_ShouldThrow()
    {
        // Arrange
        IServiceCollection services = new ServiceCollection().AddPlugboardEvents<ShopContext>();

        // Act
        void AddAgain() => services.AddPlugboardEvents<ShopContext>();

        // Assert
        Assert.That(AddAgain, Throws.InvalidOperationException.With.Message.Contains("only be called once per host"));
    }

    [Test]
    public void AddPublishingContext_WhenContextHasNoEventQueue_ShouldAddEventDeliveryToModel()
    {
        // Arrange
        using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddDbContextFactory<InvoiceContext>(static options => options.UseSqlite("Data Source=:memory:"))
            .AddPlugboardEvents<ShopContext>()
            .AddPlugboardEventsTestsEvents()
            .BuildServiceProvider();

        // Act
        using InvoiceContext context = services.GetRequiredService<IDbContextFactory<InvoiceContext>>().CreateDbContext();

        // Assert
        Assert.That(context.Model.FindEntityType(typeof(EventDelivery)), Is.Not.Null);
    }
}

[PublishingContext]
internal sealed class InvoiceContext(DbContextOptions<InvoiceContext> options) : DbContext(options);