using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Plugboard.CodeAnalysis;
using static Plugboard.Events.Generator.EventContracts;

namespace Plugboard.Events.Generator;

[Generator]
public sealed class EventGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<EquatableArray<string>> subscribeMethods = context.SyntaxProvider
            .ForAttributeWithMetadataName(SubscribeAttributeName, IsMethodDeclaration, ToSubscribeMethod)
            .WhereNotNull()
            .Collect()
            .Select(static (items, _) => items.AsEquatableArray());

        IncrementalValueProvider<EquatableArray<string>> eventContexts = context.SyntaxProvider
            .CreateSyntaxProvider(IsClassWithBaseList, ToEventContext)
            .WhereNotNull()
            .Collect()
            .Select(static (items, _) => items.AsEquatableArray());

        IncrementalValueProvider<ModuleModel> module = context.CompilationProvider
            .Select(static (compilation, _) => ToModuleModel(compilation));

        IncrementalValueProvider<RegistrationModel> registration = subscribeMethods
            .Combine(eventContexts)
            .Combine(context.GetRootNamespace())
            .Combine(module)
            .Select(static (input, _) => new RegistrationModel(input.Left.Left.Left, input.Left.Left.Right, input.Left.Right, input.Right));

        IncrementalValueProvider<EquatableArray<InterceptorInfo>> interceptors = context.SyntaxProvider
            .CreateSyntaxProvider(IsSubscribeInvocation, ToInterceptor)
            .WhereNotNull()
            .Collect()
            .Select(static (items, _) => items.AsEquatableArray());

        context.RegisterSourceOutput(registration, EmitRegistration);
        context.RegisterSourceOutput(interceptors, EmitInterceptors);
    }

    private static bool IsMethodDeclaration(SyntaxNode node, CancellationToken _) => node is MethodDeclarationSyntax;

    private static bool IsClassWithBaseList(SyntaxNode node, CancellationToken _) => node is ClassDeclarationSyntax { BaseList: not null };

    private static string? ToEventContext(GeneratorSyntaxContext context, CancellationToken cancellationToken) =>
        context.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)context.Node, cancellationToken) is { } type && IsEventContext(type)
            ? type.FullyQualifiedName
            : null;

    private static bool IsSubscribeInvocation(SyntaxNode node, CancellationToken _) =>
        node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: SubscribeMethodName } };

    private static ModuleModel ToModuleModel(Compilation compilation) => new(
        Name: compilation.Assembly.IsModule ? compilation.Assembly.ModuleName : string.Empty,
        IsPublic: compilation.Assembly.IsModule,
        ReferencedModules: compilation.SourceModule.ReferencedAssemblySymbols
            .Select(ToReferencedModule)
            .OfType<string>()
            .ToImmutableArray()
            .AsEquatableArray());

    private static string? ToReferencedModule(IAssemblySymbol assembly)
    {
        if (!assembly.IsModule)
        {
            return null;
        }

        string name = assembly.ModuleName;

        return FindType(assembly.GlobalNamespace, $"{name}EventsExtensions") is { } registration
            ? $"{registration.FullyQualifiedName}.Add{name}Events"
            : null;
    }

    private static INamedTypeSymbol? FindType(INamespaceSymbol @namespace, string name) =>
        @namespace
            .GetTypeMembers(name)
            .FirstOrDefault(static type => type.DeclaredAccessibility == Accessibility.Public)
        ?? @namespace
            .GetNamespaceMembers()
            .Select(child => FindType(child, name))
            .FirstOrDefault(static type => type is not null);

    private static string? ToSubscribeMethod(GeneratorAttributeSyntaxContext context, CancellationToken _) =>
        context.TargetSymbol is IMethodSymbol method && IsValidSubscribeMethod(method)
            ? $"{method.ContainingType.FullyQualifiedName}.{method.Name}"
            : null;

    private static InterceptorInfo? ToInterceptor(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (GetSubscribeCall(invocation, context.SemanticModel, cancellationToken) is not { Handler: { } handler } 
            || DescribeHandler(handler) is not { } signature
            || context.SemanticModel.GetInterceptableLocation(invocation, cancellationToken) is not { } location)
        {
            return null;
        }

        IEnumerable<string> arguments = signature.Extras.Select(static extra => extra.Kind switch
        {
            ExtraKind.Context => "ctx",
            ExtraKind.CancellationToken => "ct",
            ExtraKind.Service => $"sp.GetRequiredService<{extra.ServiceType}>()",
            _ => throw new InvalidOperationException($"Unknown handler parameter '{extra.Kind}'"),
        });
        string delegateType = "global::System.Func<"
            + string.Join(", ", handler.Parameters.Select(static parameter => parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))
            + ", " + handler.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">";
        string typedCall = $"typed({string.Join(", ", arguments.Prepend("e"))})";

        return new InterceptorInfo(
            Version: location.Version,
            Data: location.Data,
            Method: SubscribeMethodName,
            DelegateType: delegateType,
            Register: $"Register<{signature.EventType.FullyQualifiedName}>",
            Call: typedCall);
    }

    private static void EmitRegistration(SourceProductionContext context, RegistrationModel model)
    {
        var methods = model.SubscribeMethods.Distinct().OrderBy(static method => method, StringComparer.Ordinal).ToList();
        var contexts = model.EventContexts.Distinct().OrderBy(static eventContext => eventContext, StringComparer.Ordinal).ToList();

        var referencedModules = model.Module.ReferencedModules.OrderBy(static module => module, StringComparer.Ordinal).ToList();
        bool hasRegistration = (methods.Count > 0) || (contexts.Count > 0);

        if (!hasRegistration && (referencedModules.Count == 0))
        {
            return;
        }

        context.AddSource("Subscriptions.g.cs", TemplateTools.RenderTemplate(typeof(EventGenerator).Assembly, "Subscriptions",
            new
            {
                model.RootNamespace,
                model.Module.Name,
                Accessibility = model.Module.IsPublic ? "public" : "internal",
                HasRegistration = hasRegistration,
                SubscribeMethods = methods,
                EventContexts = contexts,
                ReferencedModules = referencedModules,
            }));
    }

    private static void EmitInterceptors(SourceProductionContext context, EquatableArray<InterceptorInfo> interceptors)
    {
        var ordered = interceptors
            .Distinct()
            .OrderBy(static interceptor => interceptor.Data, StringComparer.Ordinal)
            .Select((interceptor, index) => new { Index = index, interceptor.Version, interceptor.Data, interceptor.Method, interceptor.DelegateType, interceptor.Register, interceptor.Call })
            .ToList();

        if (ordered.Count == 0)
        {
            return;
        }

        context.AddSource("SubscriptionInterceptors.g.cs", TemplateTools.RenderTemplate(typeof(EventGenerator).Assembly, "SubscriptionInterceptors",
            new { Interceptors = ordered }));
    }

    private sealed record RegistrationModel(EquatableArray<string> SubscribeMethods, EquatableArray<string> EventContexts, string RootNamespace, ModuleModel Module);

    private sealed record ModuleModel(string Name, bool IsPublic, EquatableArray<string> ReferencedModules);

    private sealed record InterceptorInfo(int Version, string Data, string Method, string DelegateType, string Register, string Call);
}
