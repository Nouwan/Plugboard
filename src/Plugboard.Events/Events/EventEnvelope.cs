using System.Reflection;
using System.Text.Json;

namespace Plugboard.Events;

/// <summary>A published event and its metadata, stored once per subscription as a queued event.</summary>
public sealed class EventEnvelope
{
    private EventEnvelope(string name, string payload, DateTimeOffset occurredAt)
    {
        Name = name;
        Payload = payload;
        OccurredAt = occurredAt;
    }

    public string Name { get; }
    public string Payload { get; }
    public DateTimeOffset OccurredAt { get; }

    internal static EventEnvelope Create<TEvent>(TEvent integrationEvent)
    {
        string name = typeof(TEvent).GetCustomAttribute<EventAttribute>()?.Name
            ?? throw new ArgumentException($"{typeof(TEvent)} is not marked with [Event].", nameof(integrationEvent));
        return new EventEnvelope(name, JsonSerializer.Serialize(integrationEvent, EventJson.Options), DateTimeOffset.UtcNow);
    }
}