using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Funcky.DiscriminatedUnion.Migration;

/// <summary>
/// A call to the <c>Match</c> or <c>Switch</c> members the declaration fix wrote (or the generator emitted) on a
/// closed hierarchy, recognised by shape: an instance method on a closed type whose parameters are
/// <c>Func&lt;Case, TResult&gt;</c> or <c>Action&lt;Case&gt;</c>, one per case.
/// </summary>
internal sealed record MatchCall(MatchKind Kind, IInvocationOperation Invocation, INamedTypeSymbol Union, IReadOnlyList<MatchArm> Arms)
{
    private const string Func = "System.Func`2";
    private const string Action = "System.Action`1";

    public ITypeSymbol ResultType => Invocation.TargetMethod.ReturnType;

    public static MatchCall? Recognize(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;

        if (method.IsStatic
            || method.ContainingType is not { IsClosed: true } union
            || KindOf(method) is not { } kind
            || method.Parameters.Length != invocation.Arguments.Length)
        {
            return null;
        }

        var arms = new List<MatchArm>(invocation.Arguments.Length);

        foreach (var argument in invocation.Arguments)
        {
            if (argument is not { Parameter: { } parameter, ArgumentKind: ArgumentKind.Explicit }
                || CaseType(kind, method, parameter) is not { } caseType
                || !caseType.InheritsFrom(union)
                || arms.Any(a => SymbolEqualityComparer.Default.Equals(a.CaseType, caseType)))
            {
                return null;
            }

            arms.Add(new MatchArm(caseType, parameter, argument.Value));
        }

        // An empty union has nothing to switch over; a Match for a subset of the cases is not the generated one.
        return arms.Count > 0 && ClosedHierarchy.IsCoveredBy(union, arms.Select(a => a.CaseType).ToList())
            ? new MatchCall(kind, invocation, union, arms)
            : null;
    }

    private static MatchKind? KindOf(IMethodSymbol method)
        => method switch
        {
            { Name: "Match", Arity: 1 } when SymbolEqualityComparer.Default.Equals(method.ReturnType, method.TypeArguments[0]) => MatchKind.Match,
            { Name: "Switch", Arity: 0, ReturnsVoid: true } => MatchKind.Switch,
            _ => null,
        };

    private static ITypeSymbol? CaseType(MatchKind kind, IMethodSymbol method, IParameterSymbol parameter)
        => (kind, parameter.Type) switch
        {
            (MatchKind.Match, INamedTypeSymbol { TypeArguments: [var caseType, var result] } func)
                when MetadataName(func) == Func && SymbolEqualityComparer.Default.Equals(result, method.ReturnType) => caseType,
            (MatchKind.Switch, INamedTypeSymbol { TypeArguments: [var caseType] } action)
                when MetadataName(action) == Action => caseType,
            _ => null,
        };

    private static string MetadataName(INamedTypeSymbol type)
        => $"{type.ContainingNamespace.ToDisplayString()}.{type.MetadataName}";
}
