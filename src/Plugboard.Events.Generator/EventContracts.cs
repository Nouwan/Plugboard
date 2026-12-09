using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Plugboard.Events.Generator;

/// <summary>Validation shared by the analyzer (reports) and the generator (skips silently).</summary>
internal static class EventContracts
{
    public const string EventAttributeName = "Plugboard.Events.EventAttribute";
    public const string SubscribeAttributeName = "Plugboard.Events.SubscribeAttribute";
    public const string PublicRegistrationAttributeName = "Plugboard.Events.PublicEventRegistrationAttribute";
    public const string EventContextInterfaceName = "Plugboard.Events.IPublishingContext";
    public const string BuilderTypeName = "Plugboard.Events.SubscriptionsBuilder";
    public const string SubscribeMethodName = "Subscribe";
    private const string SubscriptionContextName = "Plugboard.Events.SubscriptionContext";
    private const string CancellationTokenName = "System.Threading.CancellationToken";
    private const string TaskName = "System.Threading.Tasks.Task";

    public static bool IsValidType(INamedTypeSymbol type) =>
        !type.IsGenericType && (type.IsStatic || !type.IsAbstract);

    public static AttributeData? GetAttribute(ISymbol symbol, string attributeMetadataName) =>
        symbol.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == attributeMetadataName);

    /// <summary>The name given by <c>[Event("name")]</c>, or null when the type is not marked.</summary>
    public static string? GetEventName(INamedTypeSymbol type) =>
        GetAttribute(type, EventAttributeName)?.ConstructorArguments is [{ Value: string name }] ? name : null;

    /// <summary>Works on source and metadata symbols alike, so events declared in referenced assemblies are valid too.</summary>
    public static bool IsValidEvent(INamedTypeSymbol type) =>
        GetEventName(type) is not null && IsValidType(type);

    /// <summary>A context to register: a concrete, non-generic class implementing <c>IPublishingContext</c>.</summary>
    public static bool IsEventContext(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class, IsAbstract: false, IsGenericType: false }
        && type.AllInterfaces.Any(static interfaceType => interfaceType.ToDisplayString() == EventContextInterfaceName);

    /// <summary>A <c>[Subscribe]</c> method: <c>static void</c>, public or internal, non-generic, one SubscriptionsBuilder parameter.</summary>
    public static bool IsValidSubscribeMethod(IMethodSymbol method) =>
        method is
        {
            IsStatic: true,
            ReturnsVoid: true,
            IsGenericMethod: false,
            DeclaredAccessibility: Accessibility.Public or Accessibility.Internal,
            Parameters: [{ Type: var parameterType }],
        }
        && parameterType.ToDisplayString() == BuilderTypeName
        && !method.ContainingType.IsGenericType;

    /// <summary>
    /// Describes an <c>events.Subscribe(name, handler)</c> call, or returns null when the invocation is not one. The handler
    /// argument is the lambda or method group the call passes; its signature is validated separately.
    /// </summary>
    public static SubscribeCall? GetSubscribeCall(InvocationExpressionSyntax invocation, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: SubscribeMethodName }
            || semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method
            || method.ContainingType.ToDisplayString() != BuilderTypeName
            || method.Name != SubscribeMethodName
            || invocation.ArgumentList.Arguments.Count != method.Parameters.Length)
        {
            return null;
        }

        ExpressionSyntax handlerArgument = invocation.ArgumentList.Arguments[^1].Expression;
        SymbolInfo handlerInfo = semanticModel.GetSymbolInfo(handlerArgument, cancellationToken);

        // A lambda binds to its anonymous method; a method group converted to Delegate shows up as a single candidate.
        IMethodSymbol? handler = handlerInfo.Symbol as IMethodSymbol
            ?? (handlerInfo.CandidateSymbols is [IMethodSymbol candidate] ? candidate : null);

        return new SubscribeCall(HandlerArgument: handlerArgument, Handler: handler);
    }

    /// <summary>
    /// Describes a handler delegate, or returns null when it is not <c>Task (TEvent, ...)</c> with TEvent marked
    /// [Event], followed by at most one SubscriptionContext, at most one CancellationToken and any number of services to
    /// resolve from the queued event's scope.
    /// </summary>
    public static HandlerSignature? DescribeHandler(IMethodSymbol handler)
    {
        if (handler.ReturnType.ToDisplayString() != TaskName
            || handler.Parameters is not [{ Type: INamedTypeSymbol eventType }, .. var rest]
            || !IsValidEvent(eventType))
        {
            return null;
        }

        var extras = new List<HandlerParameter>(rest.Length);

        foreach (IParameterSymbol parameter in rest)
        {
            HandlerParameter? extra = DescribeExtra(parameter.Type);

            if (extra is null || (extra.Kind != ExtraKind.Service && extras.Any(existing => existing.Kind == extra.Kind)))
            {
                return null;
            }

            extras.Add(extra);
        }

        return new HandlerSignature(eventType, extras);
    }

    /// <summary>Primitives, strings and other value types cannot be services, so they are rejected rather than resolved.</summary>
    private static HandlerParameter? DescribeExtra(ITypeSymbol type) => type.ToDisplayString() switch
    {
        SubscriptionContextName => new HandlerParameter(ExtraKind.Context, null),
        CancellationTokenName => new HandlerParameter(ExtraKind.CancellationToken, null),
        _ when type.SpecialType == SpecialType.None && type.IsReferenceType && type.TypeKind != TypeKind.Error =>
            new HandlerParameter(ExtraKind.Service, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
        _ => null,
    };
}

internal enum ExtraKind
{
    Context,
    CancellationToken,
    Service,
}

/// <param name="ServiceType">Fully qualified service type for <see cref="ExtraKind.Service"/>, otherwise null.</param>
internal sealed record HandlerParameter(ExtraKind Kind, string? ServiceType);

/// <param name="EventType">The handled event type.</param>
/// <param name="Extras">Parameters following the event, in declaration order.</param>
internal sealed record HandlerSignature(INamedTypeSymbol EventType, IReadOnlyList<HandlerParameter> Extras);

/// <param name="HandlerArgument">The lambda or method group expression passed as handler.</param>
/// <param name="Handler">The bound delegate method, or null when the argument could not be bound.</param>
internal sealed record SubscribeCall(ExpressionSyntax HandlerArgument, IMethodSymbol? Handler);
