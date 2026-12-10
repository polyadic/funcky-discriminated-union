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
            || !ClosedHierarchySupport.IsAvailable(semanticModel.Compilation))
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
}
