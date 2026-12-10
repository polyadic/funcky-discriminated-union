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

    public static IReadOnlyList<UnionVariant> InSwitchOrder(this IReadOnlyList<UnionVariant> variants)
        => variants.DerivedFirst(v => v.Symbol);

    /// <summary>
    /// Under <c>Flatten</c> a variant can derive from another variant. The generator relied on virtual dispatch;
    /// a <c>switch</c> takes the first matching arm, so every type goes before its base types. Otherwise the order stays.
    /// </summary>
    public static IReadOnlyList<T> DerivedFirst<T>(this IEnumerable<T> items, Func<T, ITypeSymbol> typeOf)
    {
        var ordered = new List<T>();

        foreach (var item in items)
        {
            var firstBase = ordered.FindIndex(o => typeOf(item).InheritsFrom(typeOf(o)));
            ordered.Insert(firstBase < 0 ? ordered.Count : firstBase, item);
        }

        return ordered;
    }
}
