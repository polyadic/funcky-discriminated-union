using Microsoft.CodeAnalysis;
using static Funcky.DiscriminatedUnion.Migration.TypeNames;
using DiscriminatedUnionModel = Funcky.DiscriminatedUnion.SourceGeneration.DiscriminatedUnion;

namespace Funcky.DiscriminatedUnion.Migration;

/// <summary>
/// Hand-written equivalents of what the generator emitted. Names are fully qualified here and reduced by the
/// simplifier afterwards, so the result reads like code a person wrote in that file.
/// </summary>
internal sealed class ClosedHierarchyMembers
{
    private const string Indent = "    ";
    private const string Indent2 = Indent + Indent;
    private const string Indent3 = Indent2 + Indent;

    private readonly DiscriminatedUnionModel _union;
    private readonly IReadOnlyList<UnionVariant> _variants;
    private readonly string _newLine;
    private readonly OverriddenMembers _overridden;
    private readonly IReadOnlyCollection<string> _typeParameterNames;

    public ClosedHierarchyMembers(DiscriminatedUnionModel union, IReadOnlyList<UnionVariant> variants, string newLine, OverriddenMembers overridden, IReadOnlyCollection<string> typeParameterNames)
    {
        _union = union;
        _variants = variants;
        _newLine = newLine;
        _overridden = overridden;
        _typeParameterNames = typeParameterNames;
    }

    private string Visibility => _union.GeneratedMethodOrClassVisibility;

    private string ResultType => _union.MatchResultTypeName;

    /// <summary>
    /// The local in each arm must not be a parameter name, nor a type parameter of <c>Match</c> (CS0412,
    /// <c>MatchResultTypeName = "value"</c>) or of the union.
    /// </summary>
    private string PatternVariable
        => Enumerable.Range(0, int.MaxValue)
            .Select(i => i == 0 ? "value" : $"value{i}")
            .First(name => name != ResultType
                && !_typeParameterNames.Contains(name)
                && _variants.All(v => v.Parameter.TrimStart('@') != name));

    private string MatchModifiers => _overridden.Match ? $"{Visibility} virtual" : Visibility;

    private string SwitchModifiers => _overridden.Switch ? $"{Visibility} virtual" : Visibility;

    public string Match()
    {
        if (_variants.Count == 0)
        {
            return $"{MatchModifiers} {ResultType} Match<{ResultType}>() => throw new global::System.InvalidOperationException();";
        }

        var arms = _variants.InSwitchOrder().Select(v => $"{Indent2}{v.TypeName} {PatternVariable} => {v.Parameter}({PatternVariable}),");
        return Lines([
            $"{MatchModifiers} {ResultType} Match<{ResultType}>({Parameters(v => $"global::System.Func<{v.TypeName}, {ResultType}>")})",
            $"{Indent}=> this switch",
            $"{Indent}{{",
            .. arms,
            $"{Indent}}};"]);
    }

    public string Switch()
    {
        if (_variants.Count == 0)
        {
            return $"{SwitchModifiers} void Switch() {{ }}";
        }

        var sections = _variants.InSwitchOrder().SelectMany(v => new[]
        {
            $"{Indent2}case {v.TypeName} {PatternVariable}:",
            $"{Indent3}{v.Parameter}({PatternVariable});",
            $"{Indent3}break;",
        });
        return Lines([
            $"{SwitchModifiers} void Switch({Parameters(v => $"global::System.Action<{v.TypeName}>")})",
            "{",
            $"{Indent}switch (this)",
            $"{Indent}{{",
            .. sections,
            $"{Indent}}}",
            "}"]);
    }

    /// <summary>
    /// The generator emitted <c>Partition</c> for any union, but the output only compiled for non-generic unions
    /// with at least two variants (a one-element tuple and the unbound union name do not compile).
    /// We only write what existed.
    /// </summary>
    public string? PartitionExtensions(INamedTypeSymbol unionSymbol)
    {
        if (!_union.GeneratePartitionExtension || unionSymbol.IsGenericType || _variants.Count < 2)
        {
            return null;
        }

        var source = $"this global::System.Collections.Generic.IEnumerable<{FullyQualified(unionSymbol)}> source";
        var namedLists = string.Join(", ", _variants.Select(v => $"{ReadOnlyList(v)} {v.PartitionName}"));
        var lists = string.Join(", ", _variants.Select(ReadOnlyList));
        var readOnlyItems = string.Join(", ", _variants.Select(v => $"{v.ItemsLocal}.AsReadOnly()"));

        return Lines([
            $"{Visibility} static partial class {_union.Type.Identifier.ValueText}EnumerableExtensions",
            "{",
            $"{Indent}public static ({namedLists}) Partition({source})",
            $"{Indent}{{",
            .. PartitionIntoLists(),
            string.Empty,
            $"{Indent2}return ({readOnlyItems});",
            $"{Indent}}}",
            string.Empty,
            $"{Indent}public static {ResultType} Partition<{ResultType}>({source}, global::System.Func<{lists}, {ResultType}> resultSelector)",
            $"{Indent}{{",
            .. PartitionIntoLists(),
            string.Empty,
            $"{Indent2}return resultSelector({readOnlyItems});",
            $"{Indent}}}",
            "}"]);
    }

    private static string ReadOnlyList(UnionVariant variant) => $"global::System.Collections.Generic.IReadOnlyList<{variant.TypeName}>";

    /// <summary>Same shape as the generator, including the call to <c>Switch</c>, so it behaves the same.</summary>
    private IEnumerable<string> PartitionIntoLists()
        => [
            .. _variants.Select(v => $"{Indent2}var {v.ItemsLocal} = new global::System.Collections.Generic.List<{v.TypeName}>();"),
            string.Empty,
            $"{Indent2}foreach (var item in source)",
            $"{Indent2}{{",
            $"{Indent3}item.Switch({string.Join(", ", _variants.Select(v => $"{v.Parameter}: {v.ItemsLocal}.Add"))});",
            $"{Indent2}}}",
        ];

    private string Parameters(Func<UnionVariant, string> formatType)
        => string.Join(", ", _variants.Select(v => $"{formatType(v)} {v.Parameter}"));

    private string Lines(IEnumerable<string> lines) => string.Join(_newLine, lines);
}
