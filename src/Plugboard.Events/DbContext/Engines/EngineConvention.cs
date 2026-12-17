using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Plugboard.Events;

internal sealed class EngineConvention(IDatabaseProvider provider) : IConventionSetPlugin, IModelFinalizingConvention
{
    private void Apply(IConventionEntityType eventTable)
    {
        switch (provider.Name)
        {
            case SqlServerEngine.Provider:
                SqlServerEngine.Apply(eventTable);
                break;
            case PostgresEngine.Provider:
                PostgresEngine.Apply(eventTable);
                break;
            case SqliteEngine.Provider:
                SqliteEngine.Apply(eventTable);
                break;
            default:
                DefaultEngine.Apply(eventTable);
                break;
        }
    }

    public ConventionSet ModifyConventions(ConventionSet conventionSet)
    {
        conventionSet.ModelFinalizingConventions.Insert(0, this);
        return conventionSet;
    }

    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        modelBuilder.Entity(typeof(EventDelivery), fromDataAnnotation: true);

        IEnumerable<IConventionEntityType> eventTables = modelBuilder.Metadata
            .GetEntityTypes()
            .Where(EventTables.ContainsTableType);

        foreach (IConventionEntityType eventTable in eventTables)
        {
            Apply(eventTable);
        }
    }
}