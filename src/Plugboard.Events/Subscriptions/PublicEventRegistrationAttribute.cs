namespace Plugboard.Events;

/// <summary>Makes the generated registration method of this assembly public, for a host in another assembly; it is internal without this.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PublicEventRegistrationAttribute : Attribute;