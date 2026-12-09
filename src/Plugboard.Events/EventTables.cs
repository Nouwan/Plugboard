using Microsoft.EntityFrameworkCore.Metadata;

namespace Plugboard.Events;

/// <summary>The names of the event tables.</summary>
public static class EventTables
{
    public const string Nodes = "QueueNodes";

    public const string EventQueue = "EventQueue";
    public const string DeadLetters = "DeadLetters";

    private static readonly Type[] Types = [typeof(QueuedEvent), typeof(DeadLetter), typeof(QueueNode)];

    internal static bool Contains(IConventionEntityType entityType) => Types.Contains(entityType.ClrType);

    internal static bool GeneratesId(IConventionProperty property) =>
        property.IsPrimaryKey() && (property.ClrType == typeof(Guid)) && (property.ValueGenerated == ValueGenerated.OnAdd);
}
