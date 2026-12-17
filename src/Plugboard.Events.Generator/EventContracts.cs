using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Plugboard.Events.Generator;

internal static class EventContracts
{
    public const string EventAttributeName = "Plugboard.Events.EventAttribute";
    public const string SubscribeAttributeName = "Plugboard.Events.SubscribeAttribute";
    public const string PublicRegistrationAttributeName = "Plugboard.Events.PublicEventRegistrationAttribute";
    public const string PublishingContextAttributeName = "Plugboard.Events.PublishingContextAttribute";
    public const string BuilderTypeName = "Plugboard.Events.SubscriptionsBuilder";
    public const string SubscribeMethodName = "Subscribe";
    private const string SubscriptionContextName = "Plugboard.Events.SubscriptionContext";
    private const string CancellationTokenName = "System.Threading.CancellationToken";
    private const string TaskName = "System.Threading.Tasks.Task";
    private const string DbContextName = "Microsoft.EntityFrameworkCore.DbContext";

    public static bool IsValidType(INamedTypeSymbol type) =>
        !type.IsGenericType && (type.IsStatic || !type.IsAbstract);

    public static AttributeData? GetAttribute(ISymbol symbol, string attributeMetadataName) =>
        symbol.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == attributeMetadataName);

    public static string? GetEventName(INamedTypeSymbol type) =>
        GetAttribute(type, EventAttributeName)?.ConstructorArguments is [{ Value: string name }] ? name : null;

    public static bool IsValidEvent(INamedTypeSymbol type) =>
        GetEventName(type) is not null && IsValidType(type);

    private static bool IsDbContext(INamedTypeSymbol type, Compilation compilation)
    {
        INamedTypeSymbol? dbContext = compilation.GetTypeByMetadataName(DbContextName);
        INamedTypeSymbol? baseType = type.BaseType;

        while (baseType is not null)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType, dbContext))
            {
                return true;
            }

            baseType = baseType.BaseType;
        }

        return false;
    }

    public static bool IsValidPublishingContext(INamedTypeSymbol type, Compilation compilation) =>
        type is { TypeKind: TypeKind.Class, IsAbstract: false, IsGenericType: false } && IsDbContext(type, compilation);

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

        IMethodSymbol? handler = handlerInfo.Symbol as IMethodSymbol
            ?? (handlerInfo.CandidateSymbols is [IMethodSymbol candidate] ? candidate : null);

        return new SubscribeCall(HandlerArgument: handlerArgument, Handler: handler);
    }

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

    private static HandlerParameter? DescribeExtra(ITypeSymbol type) => type.ToDisplayString() switch
    {
        SubscriptionContextName => new HandlerParameter(ExtraKind.Context, null),
        CancellationTokenName => new HandlerParameter(ExtraKind.CancellationToken, null),
        _ when type is { SpecialType: SpecialType.None, IsReferenceType: true } && (type.TypeKind != TypeKind.Error) =>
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

internal sealed record HandlerParameter(ExtraKind Kind, string? ServiceType);

internal sealed record HandlerSignature(INamedTypeSymbol EventType, IReadOnlyList<HandlerParameter> Extras);

internal sealed record SubscribeCall(ExpressionSyntax HandlerArgument, IMethodSymbol? Handler);
