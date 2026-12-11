using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using Microsoft.CodeAnalysis.Text;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class DocumentCleanup
{
    /// <summary>
    /// The fixes write fully qualified names and rely on this step to add imports, reduce names, casts and
    /// parentheses, and format what they inserted, in the file's own line endings.
    /// </summary>
    public static async Task<Document> CleanUpAsync(Document document, CancellationToken cancellationToken)
    {
        document = await ImportAdder.AddImportsAsync(document, Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        document = await Simplifier.ReduceAsync(document, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);

        var options = await document.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
        var newLine = DetectNewLine(await document.GetTextAsync(cancellationToken).ConfigureAwait(false));
        return await Formatter.FormatAsync(document, Formatter.Annotation, options.WithChangedOption(FormattingOptions.NewLine, newLine), cancellationToken).ConfigureAwait(false);
    }

    public static string DetectNewLine(SourceText text)
        => text.Lines.Count > 1 && text.ToString(TextSpan.FromBounds(text.Lines[0].End, text.Lines[0].EndIncludingLineBreak)) is { Length: > 0 } lineBreak
            ? lineBreak
            : "\n";
}
