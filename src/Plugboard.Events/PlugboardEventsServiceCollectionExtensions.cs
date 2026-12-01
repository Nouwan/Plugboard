using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Plugboard.Events;

/// <summary>Registers the event system on a context.</summary>
public static class PlugboardEventsServiceCollectionExtensions
{
    /// <summary>Adds the event system on the context that owns the event tables: its migrations create them and the processor runs on it.</summary>
    public static IServiceCollection AddPlugboardEvents<TContext>(this IServiceCollection services, Action<PlugboardEventsOptions>? configure = null)
        where TContext : DbContext, IEventStoreContext
    {
        services.AddOptions<PlugboardEventsOptions>()
            .Validate(static options => options.SweepInterval > TimeSpan.Zero, "SweepInterval must be positive.")
            .Validate(static options => options.NodeTimeout > TimeSpan.Zero, "NodeTimeout must be positive.")
            .Validate(static options => options.StaleDeliveryTimeout > TimeSpan.Zero, "StaleDeliveryTimeout must be positive.")
            .Validate(static options => options.Concurrency > 0, "Concurrency must be positive.")
            .Validate(static options => options.ChannelCapacity > 0, "ChannelCapacity must be positive.")
            .ValidateOnStart();

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new EventStore(typeof(TContext)));
        services.TryAddSingleton<NodeQueue>();
        // Started in this order and stopped in reverse: the host row exists before any row is reserved and outlives
        // the processor's release; the sweeper stops publishing before the processor stops reading.
        services.AddHostedService<NodeHeartbeatService<TContext>>();
        services.AddHostedService<DeliveryQueueProcessor<TContext>>();
        services.AddHostedService<DeliveryQueueSweeper<TContext>>();
        return services;
    }

    /// <summary>
    /// Hands the events <typeparamref name="TContext"/> saves to this host's workers once they are committed, and keeps
    /// the event tables out of its migrations unless it is the context given to <see cref="AddPlugboardEvents{TContext}"/>.
    /// Called by the generated registration for every <see cref="IPublishingContext"/> in a module; registering a context
    /// twice attaches it once.
    /// </summary>
    public static IServiceCollection AddEventContext<TContext>(this IServiceCollection services)
        where TContext : DbContext, IPublishingContext
    {
        services.TryAddSingleton<PublishingContextInterceptor>();
        services.TryAddSingleton<PublishingTransactionInterceptor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDbContextOptionsConfiguration<TContext>, EventContextConfiguration<TContext>>());
        return services;
    }

    /// <summary>The context that owns the event tables.</summary>
    private sealed record EventStore(Type ContextType);

    /// <summary>Applied by AddDbContext, AddDbContextPool and AddDbContextFactory when they build the context's options.</summary>
    private sealed class EventContextConfiguration<TContext> : IDbContextOptionsConfiguration<TContext>
        where TContext : DbContext
    {
        public void Configure(IServiceProvider serviceProvider, DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UsePlugboardEvents(
                serviceProvider.GetRequiredService<PublishingContextInterceptor>(),
                serviceProvider.GetRequiredService<PublishingTransactionInterceptor>(),
                owner: serviceProvider.GetService<EventStore>()?.ContextType == typeof(TContext));
    }
}
