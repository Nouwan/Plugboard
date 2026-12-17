using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Plugboard.Events.Tests.ReferencedModule;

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
    public async Task AddModuleEvents_FromAnotherAssembly_ShouldRegisterItsSubscriptions()
    {
        // Arrange
        IServiceCollection services = new ServiceCollection().AddPlugboardEvents<ShopContext>();

        // Act
        services.AddReferencedModuleEvents();

        // Assert
        await using ServiceProvider provider = services.BuildServiceProvider();
        IEnumerable<string> subscriptions = provider.GetServices<Subscription>().Select(static subscription => subscription.Name);
        Assert.That(subscriptions, Has.Exactly(1).EqualTo(ModuleSubscriptions.Name));
    }

    [Test]
    public async Task AddModuleEvents_WhenCalledTwice_ShouldRegisterItsSubscriptionsOnce()
    {
        // Arrange
        IServiceCollection services = new ServiceCollection().AddPlugboardEvents<ShopContext>().AddReferencedModuleEvents();

        // Act
        services.AddReferencedModuleEvents();

        // Assert
        await using ServiceProvider provider = services.BuildServiceProvider();
        IEnumerable<string> subscriptions = provider.GetServices<Subscription>().Select(static subscription => subscription.Name);
        Assert.That(subscriptions, Has.Exactly(1).EqualTo(ModuleSubscriptions.Name));
    }

    [Test]
    public async Task AddEventModules_WithReferencedModule_ShouldRegisterItsSubscriptions()
    {
        // Arrange
        IServiceCollection services = new ServiceCollection().AddPlugboardEvents<ShopContext>();

        // Act
        services.AddEventModules();

        // Assert
        await using ServiceProvider provider = services.BuildServiceProvider();
        IEnumerable<string> subscriptions = provider.GetServices<Subscription>().Select(static subscription => subscription.Name);
        Assert.That(subscriptions, Has.Exactly(1).EqualTo(ModuleSubscriptions.Name));
    }
}