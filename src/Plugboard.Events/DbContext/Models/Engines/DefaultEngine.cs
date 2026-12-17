using Microsoft.EntityFrameworkCore.Metadata;

namespace Plugboard.Events;

internal static class DefaultEngine
{
    public static void Apply(IConventionEntityType eventTable)
    {
        foreach (IConventionProperty id in eventTable.GetProperties().Where(EventTables.GeneratesId))
        {
            id.Builder.HasValueGenerator(typeof(Version7IdGenerator));
        }
    }
}