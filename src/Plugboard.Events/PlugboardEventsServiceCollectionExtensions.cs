using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Plugboard.Events;

/// <summary>Registers the event system on a context.</summary>
public static class PlugboardEventsServiceCollectionExtensions
{
    private sealed record EventStoreTypeMarker(Type ContextType);

    private sealed class EventContextConfiguration<TContext> : IDbContextOptionsConfiguration<TContext>
        where TContext : DbContext
    {
        public void Configure(IServiceProvider serviceProvider, DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UsePlugboardEvents(
                serviceProvider.GetRequiredService<PublishingContextInterceptor>(),
                serviceProvider.GetRequiredService<PublishingTransactionInterceptor>(),
                owner: serviceProvider.GetService<EventStoreTypeMarker>()?.ContextType == typeof(TContext));
    }

    private static void ThrowWhenAlreadyAdded(IServiceCollection services)
    {
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(EventRouter)))
        {
            throw new InvalidOperationException("AddPlugboardEvents() was already called and may only be called once per host.");
        }
    }

   /// <summary>
   /// Adds Plugboard.Events to the current IHost
   /// </summary>
   /// <param name="services">IServiceCollection to register Plugboard.Events onto</param>
   /// <param name="configure">Configure plugboard event options</param>
   /// <typeparam name="TContext">Main EF Context that owns the event tables and migrations</typeparam>
   /// <returns></returns>
    public static IServiceCollection AddPlugboardEvents<TContext>(this IServiceCollection services, Action<PlugboardEventsOptions>? configure = null)
        where TContext : DbContext, IEventStoreContext
    {
        ThrowWhenAlreadyAdded(services);

        services.AddOptions<PlugboardEventsOptions>()
            .Validate(static options => options.HeartbeatInterval > TimeSpan.Zero, "HeartbeatInterval must be positive.")
            .Validate(static options => options.PostponedCheckInterval > TimeSpan.Zero, "PostponedCheckInterval must be positive.")
            .Validate(static options => options.DeadHostCheckInterval > TimeSpan.Zero, "DeadHostCheckInterval must be positive.")
            .Validate(static options => options.StaleCheckInterval > TimeSpan.Zero, "StaleCheckInterval must be positive.")
            .Validate(static options => options.UnclaimedCheckInterval > TimeSpan.Zero, "UnclaimedCheckInterval must be positive.")
            .Validate(static options => options.StaleDeliveryTimeout > TimeSpan.Zero, "StaleEventTimeout must be positive.")
            .Validate(static options => options.Concurrency > 0, "Concurrency must be positive.")
            .ValidateOnStart();

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new EventStoreTypeMarker(typeof(TContext)));
        services.AddSingleton<Func<IEventStoreContext>>(static provider => provider.GetRequiredService<IDbContextFactory<TContext>>().CreateDbContext);
        services.AddSingleton<EventRouter>();
        services.AddSingleton(static provider => new EventPublisher(
            provider.GetRequiredService<EventRouter>(),
            provider.GetRequiredService<Func<IEventStoreContext>>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddPlugboardEventsEvents();
        services.AddHostedService<DurabilityService>();
        return services;
    }

    /// <summary>
    /// Registers TContext as a context that publishes events when saving changes
    /// </summary>
    /// <typeparam name="TContext">Type of the context that should publish events</typeparam>
    public static IServiceCollection AddPublishingContext<TContext>(this IServiceCollection services)
        where TContext : DbContext, IPublishingContext
    {
        services.TryAddSingleton<PublishingContextInterceptor>();
        services.TryAddSingleton<PublishingTransactionInterceptor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDbContextOptionsConfiguration<TContext>, EventContextConfiguration<TContext>>());
        return services;
    }
}