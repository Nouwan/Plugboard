using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Plugboard.CodeAnalysis.Tests;

internal sealed class AssemblySymbolExtensionsTests
{
    private const string Attribute = """
        namespace Plugboard;

        [System.AttributeUsage(System.AttributeTargets.Assembly)]
        public sealed class PlugboardModuleAttribute(string? name = null) : System.Attribute
        {
            public string? Name { get; } = name;
        }
        """;

    private static IAssemblySymbol Compile(string assemblyName, string source = "") => CSharpCompilation.Create(assemblyName,
        [CSharpSyntaxTree.ParseText(Attribute), CSharpSyntaxTree.ParseText(source)],
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]).Assembly;

    [Test]
    public void IsModule_WithoutModuleAttribute_ShouldBeFalse()
    {
        // Arrange
        IAssemblySymbol assembly = Compile("Acme.Shop");

        // Act
        bool isModule = assembly.IsModule;

        // Assert
        Assert.That(isModule, Is.False);
    }

    [Test]
    public void IsModule_WithModuleAttribute_ShouldBeTrue()
    {
        // Arrange
        IAssemblySymbol assembly = Compile("Acme.Shop", "[assembly: Plugboard.PlugboardModule]");

        // Act
        bool isModule = assembly.IsModule;

        // Assert
        Assert.That(isModule, Is.True);
    }

    [Test]
    public void ModuleName_WithoutCustomName_ShouldBeLastSegmentOfAssemblyName()
    {
        // Arrange
        IAssemblySymbol assembly = Compile("Acme.Shop", "[assembly: Plugboard.PlugboardModule]");

        // Act
        string name = assembly.ModuleName;

        // Assert
        Assert.That(name, Is.EqualTo("Shop"));
    }

    [Test]
    public void ModuleName_WithCustomName_ShouldBeThatName()
    {
        // Arrange
        IAssemblySymbol assembly = Compile("Acme.Warehouse", """[assembly: Plugboard.PlugboardModule("Stock")]""");

        // Act
        string name = assembly.ModuleName;

        // Assert
        Assert.That(name, Is.EqualTo("Stock"));
    }

    [Test]
    public void ModuleName_WithCharactersNotAllowedInIdentifier_ShouldLeaveThemOut()
    {
        // Arrange
        IAssemblySymbol assembly = Compile("Acme.Shop-Api");

        // Act
        string name = assembly.ModuleName;

        // Assert
        Assert.That(name, Is.EqualTo("ShopApi"));
    }
}