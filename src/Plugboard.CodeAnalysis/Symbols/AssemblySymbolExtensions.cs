using Microsoft.CodeAnalysis;

namespace Plugboard.CodeAnalysis;

public static class AssemblySymbolExtensions
{
    private const string ModuleAttributeName = "Plugboard.PlugboardModuleAttribute";

    private static AttributeData? FindModuleAttribute(IAssemblySymbol assembly) => assembly.GetAttributes()
        .FirstOrDefault(static attribute => attribute.AttributeClass?.ToDisplayString() == ModuleAttributeName);

    extension(IAssemblySymbol assembly)
    {
        public bool IsModule => FindModuleAttribute(assembly) is not null;

        public string ModuleName
        {
            get
            {
                string name = FindModuleAttribute(assembly)?.ConstructorArguments is [{ Value: string custom }]
                    ? custom
                    : assembly.Name.Split('.').Last();

                return new string([.. name.Where(static character => char.IsLetterOrDigit(character) || (character == '_'))]);
            }
        }
    }
}