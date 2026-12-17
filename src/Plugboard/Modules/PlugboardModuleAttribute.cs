namespace Plugboard;

/// <summary>
/// Marks this assembly as a module registration methods that the Plugboard packages generate become public.
/// </summary>
/// <param name="name">Overwrite the name of the module which defaults to the last part of the assembly name</param>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PlugboardModuleAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
}