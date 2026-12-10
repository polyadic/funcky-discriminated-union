using Microsoft.CodeAnalysis;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class TypeNames
{
    public static string FullyQualified(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public static bool InheritsFrom(this ITypeSymbol type, ITypeSymbol baseType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Under <c>Flatten</c> a variant can derive from another variant. The generator relied on virtual dispatch;
    /// a <c>switch</c> takes the first matching arm, so every type goes before its base types.
    /// </summary>
    public static IReadOnlyList<UnionVariant> InSwitchOrder(this IReadOnlyList<UnionVariant> variants)
    {
        var ordered = new List<UnionVariant>(variants.Count);

        foreach (var variant in variants)
        {
            var firstBase = ordered.FindIndex(o => variant.Symbol.InheritsFrom(o.Symbol));
            ordered.Insert(firstBase < 0 ? ordered.Count : firstBase, variant);
        }

        return ordered;
    }
}
