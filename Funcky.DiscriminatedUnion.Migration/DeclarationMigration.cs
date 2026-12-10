using Funcky.DiscriminatedUnion.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class DeclarationMigration
{
    private const string JsonDerivedTypeAttribute = "global::System.Text.Json.Serialization.JsonDerivedType";

    public static async Task<Solution> MigrateAsync(Document document, TypeDeclarationSyntax declaration, CancellationToken cancellationToken)
    {
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);

        if (semanticModel?.GetDeclaredSymbol(declaration, cancellationToken) is not { } unionSymbol
            || FindDiscriminatedUnionAttribute(declaration, semanticModel, cancellationToken) is not { } attribute
            || Parser.GetDiscriminatedUnionToEmit(declaration, WithoutGeneratedUnionMembers(semanticModel.Compilation), cancellationToken) is not { } union)
        {
            return document.Project.Solution;
        }

        var variants = union.Variants
            .Select(v => new UnionVariant(semanticModel.GetDeclaredSymbol(v.Type, cancellationToken)!, v.ParameterName))
            .ToList();
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var newLine = DetectNewLine(text);
        var members = new ClosedHierarchyMembers(union, variants, newLine);

        var editor = new SolutionEditor(document.Project.Solution);

        foreach (var intermediate in AbstractIntermediateTypes(unionSymbol, variants))
        {
            await CloseAsync(editor, intermediate, cancellationToken).ConfigureAwait(false);
        }

        await CloseOtherPartsAsync(editor, unionSymbol, declaration, cancellationToken).ConfigureAwait(false);

        var documentEditor = await editor.GetDocumentEditorAsync(document.Id, cancellationToken).ConfigureAwait(false);
        var jsonDerivedTypes = union.Variants
            .Zip(variants, (parsed, variant) => (parsed, variant))
            .Where(v => v.parsed.GenerateJsonDerivedTypeAttribute)
            .Select(v => JsonDerivedType(v.parsed.TypeOfTypeName, v.parsed.JsonDerivedTypeDiscriminator))
            .ToList();
        var attributePosition = AttributePosition(declaration, attribute);

        documentEditor.ReplaceNode(
            declaration,
            (current, _) => RewriteUnionDeclaration((TypeDeclarationSyntax)current, attributePosition, jsonDerivedTypes, [Member(members.Match(), newLine), Member(members.Switch(), newLine)], newLine));

        if (members.PartitionExtensions(unionSymbol) is { } partition)
        {
            var outermostType = declaration.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Last();
            documentEditor.InsertAfter(outermostType, Member(partition, newLine).WithLeadingTrivia(EndOfLine(newLine)));
        }

        return await CleanUpAsync(editor.OriginalSolution, editor.GetChangedSolution(), cancellationToken).ConfigureAwait(false);
    }

    private static AttributeSyntax? FindDiscriminatedUnionAttribute(TypeDeclarationSyntax declaration, SemanticModel semanticModel, CancellationToken cancellationToken)
        => declaration.AttributeLists
            .SelectMany(list => list.Attributes)
            .FirstOrDefault(a => semanticModel.GetSymbolInfo(a, cancellationToken).Symbol is IMethodSymbol { ContainingType: var type }
                && type.ToDisplayString() == WellKnownNames.DiscriminatedUnionAttribute);

    /// <summary>
    /// In the IDE the compilation contains the generator's output, which already carries the <c>[JsonDerivedType]</c>
    /// attributes the generator added. The generator itself never sees its own output, so the parser has to run on the
    /// compilation without it to find the same missing attributes. The attribute declaration (a separate file) stays.
    /// </summary>
    private static Compilation WithoutGeneratedUnionMembers(Compilation compilation)
        => compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(IsGeneratedUnionMembers));

    private static bool IsGeneratedUnionMembers(SyntaxTree tree)
        => Path.GetFileName(tree.FilePath) == WellKnownNames.GeneratedUnionMembersHintName
            && tree.FilePath.Contains(WellKnownNames.GeneratorAssemblyName);

    /// <summary>
    /// Under <c>Flatten</c>, abstract types between the union and its variants must be closed as well.
    /// Otherwise a <c>switch</c> over the union is not exhaustive.
    /// </summary>
    private static IEnumerable<INamedTypeSymbol> AbstractIntermediateTypes(INamedTypeSymbol union, IEnumerable<UnionVariant> variants)
        => variants
            .SelectMany(v => BaseTypesUpTo(v.Symbol, union))
            .Where(t => t.IsAbstract && !t.DeclaringSyntaxReferences.IsEmpty)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private static IEnumerable<INamedTypeSymbol> BaseTypesUpTo(INamedTypeSymbol type, INamedTypeSymbol union)
    {
        for (var current = type.BaseType; current is not null && !SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, union); current = current.BaseType)
        {
            yield return current.OriginalDefinition;
        }
    }

    private static async Task CloseAsync(SolutionEditor editor, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(SyntaxKind.AbstractKeyword)
                && editor.OriginalSolution.GetDocumentId(declaration.SyntaxTree) is { } documentId)
            {
                var documentEditor = await editor.GetDocumentEditorAsync(documentId, cancellationToken).ConfigureAwait(false);
                documentEditor.ReplaceNode(declaration, (current, _) => ((TypeDeclarationSyntax)current).WithModifiers(ReplaceAbstractWithClosed(((TypeDeclarationSyntax)current).Modifiers)));
            }
        }
    }

    /// <summary>The <c>abstract</c> modifier of a partial union may sit on another part than the attribute.</summary>
    private static async Task CloseOtherPartsAsync(SolutionEditor editor, INamedTypeSymbol union, TypeDeclarationSyntax attributedDeclaration, CancellationToken cancellationToken)
    {
        foreach (var reference in union.DeclaringSyntaxReferences)
        {
            if (await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is TypeDeclarationSyntax declaration
                && declaration != attributedDeclaration
                && declaration.Modifiers.Any(SyntaxKind.AbstractKeyword)
                && editor.OriginalSolution.GetDocumentId(declaration.SyntaxTree) is { } documentId)
            {
                var documentEditor = await editor.GetDocumentEditorAsync(documentId, cancellationToken).ConfigureAwait(false);
                documentEditor.ReplaceNode(declaration, (current, _) => ((TypeDeclarationSyntax)current).WithModifiers(RemoveAbstract(((TypeDeclarationSyntax)current).Modifiers)));
            }
        }
    }

    private static SyntaxNode RewriteUnionDeclaration(
        TypeDeclarationSyntax declaration,
        (int List, int Attribute) attributePosition,
        IReadOnlyList<AttributeListSyntax> jsonDerivedTypes,
        IReadOnlyList<MemberDeclarationSyntax> newMembers,
        string newLine)
    {
        var leadingTrivia = declaration.GetLeadingTrivia();
        var indentation = TriviaList(leadingTrivia.Reverse().TakeWhile(t => t.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse());
        var attributeLists = RemoveAttribute(declaration.AttributeLists, attributePosition)
            .AddRange(jsonDerivedTypes.Select(a => a.WithLeadingTrivia(indentation).WithTrailingTrivia(EndOfLine(newLine))));

        var rewritten = declaration
            .WithAttributeLists(attributeLists)
            .WithModifiers(ReplaceAbstractWithClosed(declaration.Modifiers));

        return AddMembersAtStart(rewritten.WithLeadingTrivia(leadingTrivia), newMembers, newLine);
    }

    private static SyntaxList<AttributeListSyntax> RemoveAttribute(SyntaxList<AttributeListSyntax> lists, (int List, int Attribute) position)
    {
        var list = lists[position.List];
        return list.Attributes.Count == 1
            ? lists.RemoveAt(position.List)
            : lists.Replace(list, list.WithAttributes(list.Attributes.RemoveAt(position.Attribute)));
    }

    private static (int List, int Attribute) AttributePosition(TypeDeclarationSyntax declaration, AttributeSyntax attribute)
    {
        var list = (AttributeListSyntax)attribute.Parent!;
        return (declaration.AttributeLists.IndexOf(list), list.Attributes.IndexOf(attribute));
    }

    private static SyntaxTokenList ReplaceAbstractWithClosed(SyntaxTokenList modifiers)
    {
        if (modifiers.Any(SyntaxKind.ClosedKeyword))
        {
            return modifiers;
        }

        var index = modifiers.IndexOf(SyntaxKind.AbstractKeyword);

        if (index >= 0)
        {
            var @abstract = modifiers[index];
            return modifiers.Replace(@abstract, Token(@abstract.LeadingTrivia, SyntaxKind.ClosedKeyword, @abstract.TrailingTrivia));
        }

        var partialIndex = modifiers.IndexOf(SyntaxKind.PartialKeyword);
        return modifiers.Insert(partialIndex >= 0 ? partialIndex : modifiers.Count, Token(SyntaxKind.ClosedKeyword).WithTrailingTrivia(Space));
    }

    private static SyntaxTokenList RemoveAbstract(SyntaxTokenList modifiers)
    {
        var index = modifiers.IndexOf(SyntaxKind.AbstractKeyword);
        return index >= 0 ? modifiers.RemoveAt(index) : modifiers;
    }

    private static TypeDeclarationSyntax AddMembersAtStart(TypeDeclarationSyntax declaration, IReadOnlyList<MemberDeclarationSyntax> newMembers, string newLine)
    {
        if (declaration.OpenBraceToken.IsKind(SyntaxKind.None))
        {
            declaration = declaration
                .WithOpenBraceToken(Token(SyntaxKind.OpenBraceToken))
                .WithCloseBraceToken(Token(SyntaxKind.CloseBraceToken))
                .WithSemicolonToken(default)
                .WithAdditionalAnnotations(Formatter.Annotation);
        }

        var separated = newMembers
            .Select((m, i) => i == 0 ? m : m.WithLeadingTrivia(m.GetLeadingTrivia().Insert(0, EndOfLine(newLine))))
            .Concat(declaration.Members.Select((m, i) => i == 0 ? m.WithLeadingTrivia(m.GetLeadingTrivia().Insert(0, EndOfLine(newLine))) : m));

        return declaration.WithMembers(List(separated));
    }

    private static AttributeListSyntax JsonDerivedType(string typeOfTypeName, string discriminator)
        => AttributeList(SingletonSeparatedList(
                Attribute(ParseName(JsonDerivedTypeAttribute))
                    .WithArgumentList(ParseAttributeArgumentList($"(typeof({typeOfTypeName}), {Literal(discriminator)})"))))
            .WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation);

    private static MemberDeclarationSyntax Member(string source, string newLine)
        => (ParseMemberDeclaration(source) ?? throw new InvalidOperationException($"Generated member does not parse: {source}"))
            .WithTrailingTrivia(EndOfLine(newLine))
            .WithAdditionalAnnotations(Formatter.Annotation, Simplifier.Annotation, Simplifier.AddImportsAnnotation);

    private static string DetectNewLine(Microsoft.CodeAnalysis.Text.SourceText text)
        => text.Lines.Count > 1 && text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(text.Lines[0].End, text.Lines[0].EndIncludingLineBreak)) is { Length: > 0 } lineBreak
            ? lineBreak
            : "\n";

    private static async Task<Solution> CleanUpAsync(Solution originalSolution, Solution solution, CancellationToken cancellationToken)
    {
        foreach (var documentId in solution.GetChanges(originalSolution).GetProjectChanges().SelectMany(p => p.GetChangedDocuments()).ToList())
        {
            var document = solution.GetDocument(documentId)!;
            document = await ImportAdder.AddImportsAsync(document, Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            document = await Simplifier.ReduceAsync(document, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);

            // Keep the file's line endings, whatever the machine running the fix uses.
            var options = await document.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
            var newLine = DetectNewLine(await document.GetTextAsync(cancellationToken).ConfigureAwait(false));
            document = await Formatter.FormatAsync(document, Formatter.Annotation, options.WithChangedOption(FormattingOptions.NewLine, newLine), cancellationToken).ConfigureAwait(false);
            solution = document.Project.Solution;
        }

        return solution;
    }
}
