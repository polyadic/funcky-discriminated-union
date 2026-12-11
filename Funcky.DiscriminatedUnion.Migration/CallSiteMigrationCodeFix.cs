using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Funcky.DiscriminatedUnion.Migration;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CallSiteMigrationCodeFix))]
[Shared]
public sealed class CallSiteMigrationCodeFix : CodeFixProvider
{
    private const string Title = "Replace with switch";

    public override ImmutableArray<string> FixableDiagnosticIds => [Diagnostics.MigrateCallSite.Id];

    /// <summary>
    /// Calls nest (<c>literal: l => l.Match(...)</c>), so batch merging of independent edits does not work.
    /// All calls of a document are rewritten one after another, innermost first, each on a fresh semantic model.
    /// </summary>
    public override FixAllProvider GetFixAllProvider()
        => FixAllProvider.Create(async (context, document, diagnostics)
            => await RewriteAsync(document, diagnostics.Select(d => d.Location.SourceSpan), context.CancellationToken).ConfigureAwait(false));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);

        if (root is null
            || semanticModel is null
            || FindInvocation(root, context.Span) is not { } invocation
            || CallSiteMigration.TryRewrite(root, semanticModel, invocation, context.CancellationToken) is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                Title,
                cancellationToken => RewriteAsync(context.Document, [context.Span], cancellationToken),
                equivalenceKey: nameof(CallSiteMigrationCodeFix)),
            context.Diagnostics);
    }

    private static InvocationExpressionSyntax? FindInvocation(SyntaxNode root, TextSpan span)
        => root.FindNode(span, getInnermostNodeForTie: true).FirstAncestorOrSelf<InvocationExpressionSyntax>();

    private static async Task<Document> RewriteAsync(Document document, IEnumerable<TextSpan> spans, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);

        if (root is null)
        {
            return document;
        }

        var targets = spans
            .Select(span => FindInvocation(root, span))
            .OfType<InvocationExpressionSyntax>()
            .Distinct()
            .OrderByDescending(i => i.SpanStart)
            .Select(i => (Invocation: i, Annotation: new SyntaxAnnotation()))
            .ToList();
        var annotations = targets.ToDictionary(t => t.Invocation, t => t.Annotation);
        document = document.WithSyntaxRoot(root.ReplaceNodes(annotations.Keys, (original, current) => current.WithAdditionalAnnotations(annotations[original])));

        foreach (var (_, annotation) in targets)
        {
            var currentRoot = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var semanticModel = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;

            if (currentRoot.GetAnnotatedNodes(annotation).OfType<InvocationExpressionSyntax>().FirstOrDefault() is { } invocation
                && CallSiteMigration.TryRewrite(currentRoot, semanticModel, invocation, cancellationToken) is { } rewritten)
            {
                document = document.WithSyntaxRoot(rewritten);
            }
        }

        return await DocumentCleanup.CleanUpAsync(document, cancellationToken).ConfigureAwait(false);
    }
}
