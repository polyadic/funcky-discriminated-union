using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class Trivia
{
    /// <summary>
    /// The leading trivia for the token after a removed token or node: comments, documentation and directives
    /// written around the removed part move to the next token. When the removed part ended its line, its indentation
    /// is dropped, because the next token brings its own.
    /// </summary>
    public static SyntaxTriviaList MergeIntoNext(SyntaxTriviaList removedLeading, SyntaxTriviaList removedTrailing, SyntaxTriviaList nextLeading)
    {
        var trailingContent = removedTrailing.SkipWhile(IsWhitespace).ToList();

        if (trailingContent.Any(t => !IsWhitespace(t) && !t.IsKind(SyntaxKind.EndOfLineTrivia)))
        {
            return TriviaList(removedLeading.Concat(trailingContent).Concat(nextLeading));
        }

        var leading = removedTrailing.Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia))
            ? removedLeading.Reverse().SkipWhile(IsWhitespace).Reverse()
            : removedLeading;
        return TriviaList(leading.Concat(nextLeading));
    }

    /// <summary>The whitespace at the end of a leading trivia list: the indentation of the token's line.</summary>
    public static SyntaxTriviaList Indentation(SyntaxTriviaList leading)
        => TriviaList(leading.Reverse().TakeWhile(IsWhitespace).Reverse());

    /// <summary>
    /// <c>#if</c>, <c>#elif</c>, <c>#else</c>, <c>#endif</c> or excluded code around declarations (not inside member
    /// bodies). The fixes only see the active configuration; such a declaration differs between configurations.
    /// </summary>
    public static bool HasConditionalCompilation(SyntaxNode node)
        => node.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.Kind() is SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia or SyntaxKind.ElseDirectiveTrivia
                or SyntaxKind.EndIfDirectiveTrivia or SyntaxKind.DisabledTextTrivia)
            .Any(t => !IsInsideMemberBody(t));

    private static bool IsInsideMemberBody(SyntaxTrivia trivia)
        => trivia.Token.Parent?.AncestorsAndSelf().Any(n => n is Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax
            or Microsoft.CodeAnalysis.CSharp.Syntax.ArrowExpressionClauseSyntax
            or Microsoft.CodeAnalysis.CSharp.Syntax.EqualsValueClauseSyntax) ?? false;

    private static bool IsWhitespace(SyntaxTrivia trivia) => trivia.IsKind(SyntaxKind.WhitespaceTrivia);
}
