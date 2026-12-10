using Microsoft.EntityFrameworkCore.Metadata;

namespace Plugboard.Events;

internal static class EventTables
{
    public const string Nodes = "QueueNodes";

    public const string EventQueue = "EventQueue";
    public const string DeadLetters = "DeadLetters";

    private static readonly Type[] TableTypes = [typeof(EventDelivery), typeof(DeadLetter), typeof(QueueNode)];
    internal static bool ContainsTableType(IConventionEntityType entityType) => TableTypes.Contains(entityType.ClrType);

    internal static bool GeneratesId(IConventionProperty property) =>
        property.IsPrimaryKey() && (property.ClrType == typeof(Guid)) && (property.ValueGenerated == ValueGenerated.OnAdd);
}
