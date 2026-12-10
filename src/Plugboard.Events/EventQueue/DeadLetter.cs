using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Plugboard.Events;

/// <summary>A queued event that failed for the last time</summary>
[EntityTypeConfiguration(typeof(DeadLetterConfiguration))]
public sealed class DeadLetter
{
    private DeadLetter(Guid id, string name, string payload, DateTimeOffset occurredAt, string subscription,
        int attempts, string error, DateTimeOffset failedAt)
    {
        Id = id;
        Name = name;
        Payload = payload;
        OccurredAt = occurredAt;
        Subscription = subscription;
        Attempts = attempts;
        Error = error;
        FailedAt = failedAt;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string Payload { get; }
    public DateTimeOffset OccurredAt { get; }
    public string Subscription { get; }
    public int Attempts { get; }
    public string Error { get; }
    public DateTimeOffset FailedAt { get; }

    internal static DeadLetter Create(EventDelivery item, string error, DateTimeOffset now) =>
        new(item.Id, item.Name, item.Payload, item.OccurredAt, item.Subscription, item.Attempts, error, now);
}

internal sealed class DeadLetterConfiguration : IEntityTypeConfiguration<DeadLetter>
{
    public void Configure(EntityTypeBuilder<DeadLetter> builder)
    {
        builder.ToTable(EventTables.DeadLetters);
        builder.HasKey(deadLetter => deadLetter.Id);
        builder.Property(deadLetter => deadLetter.Id).ValueGeneratedNever();
        builder.Property(deadLetter => deadLetter.Name).HasMaxLength(200);
        builder.Property(deadLetter => deadLetter.Payload);
        builder.Property(deadLetter => deadLetter.OccurredAt);
        builder.Property(deadLetter => deadLetter.Subscription).HasMaxLength(200);
        builder.Property(deadLetter => deadLetter.Attempts);
        builder.Property(deadLetter => deadLetter.Error);
        builder.Property(deadLetter => deadLetter.FailedAt);
    }
}