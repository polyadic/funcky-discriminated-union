using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Funcky.DiscriminatedUnion.Migration;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DeclarationMigrationCodeFix))]
[Shared]
public sealed class DeclarationMigrationCodeFix : CodeFixProvider
{
    private const string Title = "Migrate to a closed hierarchy";

    public override ImmutableArray<string> FixableDiagnosticIds => [Diagnostics.MigrateDeclaration.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);

        if (root?.FindToken(context.Span.Start).Parent?.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration
            || semanticModel is null
            || !ClosedHierarchySupport.IsAvailable(semanticModel.Compilation)
            || !DeclarationMigration.CanMigrate(declaration, semanticModel, context.CancellationToken)
            || !await AllLinkedTargetsSupportClosedAsync(context.Document, context.CancellationToken).ConfigureAwait(false))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                Title,
                cancellationToken => DeclarationMigration.MigrateAsync(context.Document, declaration, cancellationToken),
                equivalenceKey: nameof(DeclarationMigrationCodeFix)),
            context.Diagnostics);
    }

    /// <summary>
    /// A multi-targeting project (<c>net8.0;net11.0</c>) compiles the same file once per target framework. The fix
    /// changes the file for all of them, so every one must support <c>closed</c>.
    /// </summary>
    private static async Task<bool> AllLinkedTargetsSupportClosedAsync(Document document, CancellationToken cancellationToken)
    {
        foreach (var linkedId in document.GetLinkedDocumentIds())
        {
            if (document.Project.Solution.GetDocument(linkedId) is not { } linked
                || await linked.Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation
                || !ClosedHierarchySupport.IsAvailable(compilation))
            {
                return false;
            }
        }

        return true;
    }
}
