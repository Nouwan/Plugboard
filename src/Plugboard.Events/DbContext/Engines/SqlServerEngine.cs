using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Plugboard.Events;

internal static class SqlServerEngine
{
    public const string Provider = "Microsoft.EntityFrameworkCore.SqlServer";

    public static void Apply(IConventionEntityType eventTable)
    {
        foreach (IConventionProperty id in eventTable.GetProperties().Where(EventTables.GeneratesId))
        {
            id.Builder.HasValueGenerator(typeof(SequentialGuidValueGenerator));
        }
    }
}