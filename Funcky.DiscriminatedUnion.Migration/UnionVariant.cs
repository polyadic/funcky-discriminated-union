using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Funcky.DiscriminatedUnion.Migration;

internal sealed record UnionVariant(INamedTypeSymbol Symbol, string ParameterName)
{
    public string TypeName => TypeNames.FullyQualified(Symbol);

    /// <summary>Same escaping as the generator: only reserved keywords get an <c>@</c>.</summary>
    public string Parameter => SyntaxFacts.GetKeywordKind(ParameterName) != SyntaxKind.None ? $"@{ParameterName}" : ParameterName;

    public string PartitionName => char.ToUpperInvariant(ParameterName[0]) + ParameterName.Substring(1);

    public string ItemsLocal => $"{ParameterName}Items";
}
