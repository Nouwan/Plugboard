using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Plugboard.Events;

/// <summary>
/// An event queued for one subscription
/// </summary>
[EntityTypeConfiguration(typeof(QueuedEventConfiguration))]
public sealed class QueuedEvent
{
    [JsonConstructor]
    private QueuedEvent(string name, string payload, DateTimeOffset occurredAt, string subscription,
        int attempts, NodeId? lockedBy, DateTimeOffset? notBefore, DateTimeOffset updatedAt)
    {
        Name = name;
        Payload = payload;
        OccurredAt = occurredAt;
        Subscription = subscription;
        Attempts = attempts;
        LockedBy = lockedBy;
        NotBefore = notBefore;
        UpdatedAt = updatedAt;
    }

    [JsonInclude]
    public Guid Id { get; private init; }
    public string Name { get; }
    public string Payload { get; }
    public DateTimeOffset OccurredAt { get; }
    public string Subscription { get; }
    public int Attempts { get; private set; }
    public NodeId? LockedBy { get; private set; }
    public DateTimeOffset? NotBefore { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    internal static QueuedEvent RetryDeadLetter(DeadLetter deadLetter) =>
        new(deadLetter.Name, deadLetter.Payload, deadLetter.OccurredAt, deadLetter.Subscription,
            attempts: 0, lockedBy: null, notBefore: null, DateTimeOffset.UtcNow)
        {
            Id = deadLetter.Id,
        };

    internal static QueuedEvent Create(EventEnvelope envelope, string subscription, DateTimeOffset now) =>
        new(envelope.Name, envelope.Payload, envelope.OccurredAt, subscription,
            attempts: 0, lockedBy: null, notBefore: null, now);

    internal static QueuedEvent CreateNotDurable(EventEnvelope envelope, string subscription, NodeId node, DateTimeOffset now) =>
        new(envelope.Name, envelope.Payload, envelope.OccurredAt, subscription,
            attempts: 1, lockedBy: node, notBefore: null, now)
        {
            Id = Guid.CreateVersion7(),
        };

    internal TEvent Read<TEvent>() => JsonSerializer.Deserialize<TEvent>(Payload, EventJson.Options)!;

    internal void Reserve(NodeId node, DateTimeOffset now)
    {
        LockedBy = node;
        NotBefore = null;
        Attempts++;
        UpdatedAt = now;
    }
}

internal sealed class QueuedEventConfiguration : IEntityTypeConfiguration<QueuedEvent>
{
    public void Configure(EntityTypeBuilder<QueuedEvent> builder)
    {
        builder.ToTable(EventTables.EventQueue);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedOnAdd();
        builder.Property(item => item.Name).HasMaxLength(200);
        builder.Property(item => item.Payload);
        builder.Property(item => item.OccurredAt);
        builder.Property(item => item.Subscription).HasMaxLength(200);
        builder.Property(item => item.LockedBy).HasConversion(NodeId.Converter).HasMaxLength(200).IsConcurrencyToken();
        builder.Property(item => item.Attempts).IsConcurrencyToken();
        builder.Property(item => item.NotBefore);
        builder.Property(item => item.UpdatedAt).IsRequired();
        builder.HasIndex(item => new { item.LockedBy, item.NotBefore });
    }
}