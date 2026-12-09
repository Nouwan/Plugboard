using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Plugboard.Events;

internal static class EventsOptionsBuilderExtensions
{
    public static TBuilder UsePlugboardEvents<TBuilder>(this TBuilder builder, PublishingContextInterceptor saves,
        PublishingTransactionInterceptor transactions, bool owner)
        where TBuilder : DbContextOptionsBuilder
    {
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new EventsOptionsExtension(owner));
        builder.AddInterceptors(saves, transactions);
        return builder;
    }
}

internal sealed class EventsOptionsExtension(bool owner) : IDbContextOptionsExtension
{
    public bool Owner { get; } = owner;

    public DbContextOptionsExtensionInfo Info => field ??= new ExtensionInfo(this);

    public void ApplyServices(IServiceCollection services)
    {
        services.AddScoped<IConventionSetPlugin, EngineConvention>();

        if (!Owner)
        {
            services.AddScoped<IConventionSetPlugin, ExcludeEventTablesFromMigrations>();
        }
    }

    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ExtensionInfo(EventsOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        private new EventsOptionsExtension Extension => (EventsOptionsExtension)base.Extension;

        public override bool IsDatabaseProvider => false;

        public override string LogFragment => Extension.Owner ? "PlugboardEvents(owner) " : "PlugboardEvents ";

        public override int GetServiceProviderHashCode() => Extension.Owner.GetHashCode();

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) =>
            other is ExtensionInfo info && info.Extension.Owner == Extension.Owner;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) =>
            debugInfo["PlugboardEvents:Owner"] = Extension.Owner.ToString();
    }

    /// <summary>Marks the event tables excluded from migrations once the model is complete.</summary>
    private sealed class ExcludeEventTablesFromMigrations : IConventionSetPlugin, IModelFinalizingConvention
    {
        public ConventionSet ModifyConventions(ConventionSet conventionSet)
        {
            conventionSet.ModelFinalizingConventions.Add(this);
            return conventionSet;
        }

        public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
        {
            foreach (IConventionEntityType eventTable in modelBuilder.Metadata.GetEntityTypes().Where(EventTables.Contains))
            {
                eventTable.Builder.ExcludeTableFromMigrations(true);
            }
        }
    }
}