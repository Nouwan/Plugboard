namespace Plugboard.Events;

internal sealed record EventDeliveries(IReadOnlyList<EventDelivery> Durable, IReadOnlyList<EventDelivery> NotDurable);