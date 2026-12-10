using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class ClosedHierarchy
{
    private static readonly ConditionalWeakTable<INamedTypeSymbol, StrongBox<ImmutableArray<INamedTypeSymbol>>> ConcreteTypesCache = new();

    /// <summary>
    /// Whether every concrete type of the closed hierarchy is one of the cases or derives from one. A <c>Match</c>
    /// written for a subset of the cases is not the one the declaration fix wrote; rewriting it would drop the
    /// handling of the other cases.
    /// </summary>
    public static bool IsCoveredBy(INamedTypeSymbol union, IReadOnlyCollection<ITypeSymbol> cases)
        => ConcreteTypes(union.OriginalDefinition)
            .All(type => cases.Any(c => SymbolEqualityComparer.Default.Equals(type, c.OriginalDefinition) || type.InheritsFrom(c)));

    /// <summary>All types in the union's assembly that derive from it, directly or not.</summary>
    public static IEnumerable<INamedTypeSymbol> DerivedTypes(INamedTypeSymbol union)
        => AllTypes(union.ContainingAssembly.GlobalNamespace).Where(t => t.InheritsFrom(union));

    /// <summary>A closed hierarchy lives in one assembly, so its concrete types are all found there.</summary>
    private static ImmutableArray<INamedTypeSymbol> ConcreteTypes(INamedTypeSymbol union)
        => ConcreteTypesCache.GetValue(
            union,
            u => new StrongBox<ImmutableArray<INamedTypeSymbol>>(
                AllTypes(u.ContainingAssembly.GlobalNamespace).Where(t => !t.IsAbstract && t.InheritsFrom(u)).ToImmutableArray())).Value;

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceOrTypeSymbol container)
        => container.GetMembers().SelectMany(member => member switch
        {
            INamespaceSymbol @namespace => AllTypes(@namespace),
            INamedTypeSymbol type => AllTypes(type).Prepend(type),
            _ => [],
        });
}
