using Microsoft.EntityFrameworkCore.Metadata;

namespace Plugboard.Events;

internal static class PostgresEngine
{
    public const string Provider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    public static void Apply(IConventionEntityType eventTable)
    {
        foreach (IConventionProperty id in eventTable.GetProperties().Where(EventTables.GeneratesId))
        {
            id.Builder.HasValueGenerator(typeof(Version7IdGenerator));
        }
    }
}