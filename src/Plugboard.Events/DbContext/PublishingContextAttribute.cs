namespace Plugboard.Events;

/// <summary>
/// Marks a DbContext as publishing events when it saves changes
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PublishingContextAttribute : Attribute;