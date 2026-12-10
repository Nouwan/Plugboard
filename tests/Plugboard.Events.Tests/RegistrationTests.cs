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
        Action addAgain = () => services.AddPlugboardEvents<ShopContext>();

        // Assert
        Assert.That(addAgain, Throws.InvalidOperationException.With.Message.Contains("only be called once per host"));
    }
}
