using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Plugboard.Events;

internal static class SqliteEngine
{
    public const string Provider = "Microsoft.EntityFrameworkCore.Sqlite";

    private static readonly ValueConverter<DateTimeOffset, long> UtcTicks = new(
        static timestamp => timestamp.UtcTicks,
        static ticks => new DateTimeOffset(ticks, TimeSpan.Zero));

    private static bool IsTimestamp(IConventionProperty property) =>
        (property.ClrType == typeof(DateTimeOffset)) || (property.ClrType == typeof(DateTimeOffset?));

    private static void GenerateVersion7Ids(IConventionEntityType eventTable)
    {
        foreach (IConventionProperty id in eventTable.GetProperties().Where(EventTables.GeneratesId))
        {
            id.Builder.HasValueGenerator(typeof(Version7IdGenerator));
        }
    }

    private static void StoreTimestampsAsNumbers(IConventionEntityType eventTable)
    {
        foreach (IConventionProperty timestamp in eventTable.GetProperties().Where(IsTimestamp))
        {
            timestamp.Builder.HasConversion(UtcTicks);
        }
    }

    public static void Apply(IConventionEntityType eventTable)
    {
        GenerateVersion7Ids(eventTable);
        StoreTimestampsAsNumbers(eventTable);
    }
}