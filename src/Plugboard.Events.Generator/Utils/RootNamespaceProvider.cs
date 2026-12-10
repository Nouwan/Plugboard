using Microsoft.CodeAnalysis;

namespace Plugboard.Events.Generator.Utils;

internal static class RootNamespaceProvider
{
    extension(IncrementalGeneratorInitializationContext context)
    {
        public IncrementalValueProvider<string> GetRootNamespace() =>
            context.AnalyzerConfigOptionsProvider
                .Select(static (options, _) =>
                    options.GlobalOptions.TryGetValue("build_property.RootNamespace", out string? value)
                        ? value
                        : throw new InvalidOperationException("Could not find root namespace"));
    }
}
