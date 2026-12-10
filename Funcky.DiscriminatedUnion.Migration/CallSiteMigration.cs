using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Simplification;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Funcky.DiscriminatedUnion.Migration;

/// <summary>
/// Rewrites one <c>Match</c> call into a <c>switch</c> expression and one <c>Switch</c> call into a <c>switch</c>
/// statement. Returns <see langword="null"/> whenever the result would not be equivalent; the diagnostic then
/// stays without a fix.
/// </summary>
internal static class CallSiteMigration
{
    private const string ExpressionTreeType = "System.Linq.Expressions.Expression`1";

    private static readonly SymbolDisplayFormat CastFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static SyntaxNode? TryRewrite(SyntaxNode root, SemanticModel semanticModel, InvocationExpressionSyntax invocation, CancellationToken cancellationToken)
    {
        if (semanticModel.GetOperation(invocation, cancellationToken) is not IInvocationOperation operation
            || MatchCall.Recognize(operation) is not { } call
            || Receiver(invocation, operation) is not { } receiver
            || IsInExpressionTree(invocation, semanticModel, cancellationToken))
        {
            return null;
        }

        var context = new ArmContext(call.Kind, semanticModel, invocation.SpanStart, cancellationToken);
        var arms = call.Arms.OrderBy(a => a.Parameter.Ordinal).DerivedFirst(a => a.CaseType).Select(context.Convert).ToList();

        if (arms.Any(a => a is null))
        {
            return null;
        }

        return call.Kind == MatchKind.Match
            ? RewriteMatch(root, invocation, call, receiver, arms!, EndOfLine(DocumentCleanup.DetectNewLine(root.SyntaxTree.GetText(cancellationToken))))
            : RewriteSwitch(root, invocation, receiver, arms!, EndOfLine(DocumentCleanup.DetectNewLine(root.SyntaxTree.GetText(cancellationToken))));
    }

    /// <summary>Only calls on the union type itself: on a case type, the other arms could never match.</summary>
    private static ExpressionSyntax? Receiver(InvocationExpressionSyntax invocation, IInvocationOperation operation)
        => operation.Instance switch
        {
            null => null,
            { Type: var type } when !SymbolEqualityComparer.Default.Equals(type, operation.TargetMethod.ContainingType) => null,
            { IsImplicit: true } => ThisExpression(),
            _ => invocation.Expression is MemberAccessExpressionSyntax { Expression: not BaseExpressionSyntax and var expression }
                ? expression.WithoutTrivia()
                : null,
        };

    /// <summary>Expression trees cannot contain a <c>switch</c> expression.</summary>
    private static bool IsInExpressionTree(SyntaxNode node, SemanticModel semanticModel, CancellationToken cancellationToken)
        => node.Ancestors()
            .OfType<AnonymousFunctionExpressionSyntax>()
            .Any(f => semanticModel.GetTypeInfo(f, cancellationToken).ConvertedType is INamedTypeSymbol { OriginalDefinition: var definition }
                && $"{definition.ContainingNamespace.ToDisplayString()}.{definition.MetadataName}" == ExpressionTreeType);

    private static SyntaxNode? RewriteMatch(SyntaxNode root, InvocationExpressionSyntax invocation, MatchCall call, ExpressionSyntax receiver, IReadOnlyList<ConvertedArm> arms, SyntaxTrivia newLine)
    {
        // A switch expression has the natural type of its arms; Match had TResult. Cast when they may differ.
        var needsCast = arms.Any(a => !SymbolEqualityComparer.Default.Equals(a.Type, call.ResultType));

        if (needsCast && ContainsAnonymousType(call.ResultType))
        {
            return null;
        }

        var armList = SeparatedList<SwitchExpressionArmSyntax>(arms.SelectMany(a => new SyntaxNodeOrToken[]
        {
            SwitchExpressionArm(a.Pattern, a.Expression!.WithoutTrivia()),
            Token(SyntaxKind.CommaToken).WithTrailingTrivia(newLine),
        }));

        // The formatter keeps a switch expression on one line unless the line breaks are already there.
        var switchExpression = SwitchExpression(
            receiver.WithTrailingTrivia(Space),
            Token(SyntaxKind.SwitchKeyword),
            Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(newLine).WithTrailingTrivia(newLine),
            armList,
            Token(SyntaxKind.CloseBraceToken));
        ExpressionSyntax replacement = switchExpression;

        if (needsCast)
        {
            var type = ParseTypeName(call.ResultType.ToDisplayString(CastFormat)).WithAdditionalAnnotations(Simplifier.Annotation);
            replacement = CastExpression(type, ParenthesizedExpression(replacement));
        }

        if (NeedsParentheses(invocation))
        {
            replacement = ParenthesizedExpression(replacement);
        }

        // A discarded Match result: a switch expression is not a valid statement on its own.
        if (invocation.Parent is ExpressionStatementSyntax)
        {
            replacement = AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, Discard(), replacement);
        }

        // Only the names the fix writes carry the simplifier annotation; the arm bodies are the user's code and stay as written.
        return root.ReplaceNode(invocation, replacement.WithTriviaFrom(invocation).WithAdditionalAnnotations(Formatter.Annotation));
    }

    /// <summary>
    /// A switch expression binds tighter than the binary operators but looser than primary and unary expressions,
    /// ranges and casts. As an operand of those it needs parentheses.
    /// </summary>
    private static bool NeedsParentheses(InvocationExpressionSyntax invocation)
        => invocation.Parent switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Expression == invocation,
            ConditionalAccessExpressionSyntax conditionalAccess => conditionalAccess.Expression == invocation,
            ElementAccessExpressionSyntax elementAccess => elementAccess.Expression == invocation,
            InvocationExpressionSyntax outer => outer.Expression == invocation,
            SwitchExpressionSyntax outer => outer.GoverningExpression == invocation,
            PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or CastExpressionSyntax or AwaitExpressionSyntax or RangeExpressionSyntax => true,
            _ => false,
        };

    /// <summary>
    /// Built by the parser, not <c>SyntaxFactory.Identifier</c>: only the parser marks <c>_</c> as a discard and gives
    /// <c>@byte</c> the value <c>byte</c>. The compiler binds the tree as built, so this matters before any reparse.
    /// </summary>
    private static SyntaxToken ParsedIdentifier(string name) => ParseToken(name);

    private static ExpressionSyntax Discard() => ParseExpression("_");

    private static bool ContainsAnonymousType(ITypeSymbol type)
        => type switch
        {
            { IsAnonymousType: true } => true,
            IArrayTypeSymbol array => ContainsAnonymousType(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsAnonymousType),
            _ => false,
        };

    private static SyntaxNode? RewriteSwitch(SyntaxNode root, InvocationExpressionSyntax invocation, ExpressionSyntax receiver, IReadOnlyList<ConvertedArm> arms, SyntaxTrivia newLine)
    {
        var sections = arms.Select(a => SwitchSection(
            SingletonList(Label(a.Pattern)),
            List(SectionStatements(a.Statements!))));
        var governing = receiver is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : receiver;
        var switchStatement = SwitchStatement(governing).WithSections(List(sections))
            .WithAdditionalAnnotations(Formatter.Annotation);

        return invocation.Parent switch
        {
            ExpressionStatementSyntax statement
                => root.ReplaceNode(statement, switchStatement.WithTriviaFrom(statement)),
            ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } method }
                => root.ReplaceNode(method, method.WithExpressionBody(null).WithSemicolonToken(default).WithBody(Block(switchStatement)).WithAdditionalAnnotations(Formatter.Annotation)),
            ArrowExpressionClauseSyntax { Parent: LocalFunctionStatementSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } function }
                => root.ReplaceNode(function, function.WithExpressionBody(null).WithSemicolonToken(default).WithBody(Block(switchStatement)).WithAdditionalAnnotations(Formatter.Annotation)),
            LambdaExpressionSyntax lambda when lambda.ExpressionBody == invocation
                => root.ReplaceNode(lambda, lambda.WithExpressionBody(null).WithBlock(MultiLineBlock(switchStatement, newLine, LineIndentation(root, lambda))).WithAdditionalAnnotations(Formatter.Annotation)),
            _ => null,
        };
    }

    /// <summary>
    /// The formatter keeps a new lambda block on one line unless its braces are on their own lines, and it does not
    /// indent braces it did not place. They get the indentation of the line the lambda starts on.
    /// </summary>
    private static BlockSyntax MultiLineBlock(StatementSyntax statement, SyntaxTrivia newLine, SyntaxTrivia indentation)
        => Block(
            Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(newLine, indentation).WithTrailingTrivia(newLine),
            SingletonList(statement.WithTrailingTrivia(newLine)),
            Token(SyntaxKind.CloseBraceToken).WithLeadingTrivia(indentation));

    private static SyntaxTrivia LineIndentation(SyntaxNode root, SyntaxNode node)
    {
        var text = root.SyntaxTree.GetText();
        var line = text.Lines.GetLineFromPosition(node.SpanStart).ToString();
        return Whitespace(line.Substring(0, line.Length - line.TrimStart().Length));
    }

    private static SwitchLabelSyntax Label(PatternSyntax pattern)
        => pattern is ConstantPatternSyntax constant
            ? CaseSwitchLabel(constant.Expression, Token(SyntaxKind.ColonToken))
            : CasePatternSwitchLabel(pattern, Token(SyntaxKind.ColonToken));

    /// <summary>
    /// Locals declared directly in a switch section are scoped to the whole switch block, so a body that declares
    /// any gets its own block. Otherwise two sections declaring the same name would clash.
    /// </summary>
    private static IEnumerable<StatementSyntax> SectionStatements(IReadOnlyList<StatementSyntax> statements)
        => statements.Any(DeclaresVariables)
            ? [Block(statements), BreakStatement()]
            : [.. statements, BreakStatement()];

    private static bool DeclaresVariables(StatementSyntax statement)
        => statement is LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax
            || statement
                .DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or BlockSyntax or LocalFunctionStatementSyntax))
                .OfType<SingleVariableDesignationSyntax>()
                .Any();

    private sealed record ConvertedArm(PatternSyntax Pattern, ExpressionSyntax? Expression, ITypeSymbol? Type, IReadOnlyList<StatementSyntax>? Statements);

    private sealed class ArmContext(MatchKind kind, SemanticModel semanticModel, int position, CancellationToken cancellationToken)
    {
        public ConvertedArm? Convert(MatchArm arm)
            => arm.Handler switch
            {
                IDelegateCreationOperation { Target: IAnonymousFunctionOperation function } when function.Syntax is LambdaExpressionSyntax lambda
                    => FromLambda(arm, function, lambda),
                IDelegateCreationOperation { Target: IMethodReferenceOperation reference } when IsSideEffectFree(reference.Instance)
                    => FromCallable(arm, (ExpressionSyntax)reference.Syntax, reference.Method.ReturnType),
                var value when IsSideEffectFreeReference(Unwrap(value))
                    => FromCallable(arm, (ExpressionSyntax)value.Syntax, arm.Parameter.Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? invoke.ReturnType : null),
                _ => null,
            };

        private static bool IsSideEffectFreeReference(IOperation operation)
            => operation is ILocalReferenceOperation or IParameterReferenceOperation
                || (operation is IFieldReferenceOperation field && IsSideEffectFree(field.Instance));

        private static IOperation Unwrap(IOperation operation)
            => operation is IConversionOperation { IsImplicit: true, Operand: var operand } ? Unwrap(operand) : operation;

        /// <summary>Argument expressions were evaluated once up front; a switch evaluates only one. Only allow what has no side effects.</summary>
        private static bool IsSideEffectFree(IOperation? instance)
            => instance switch
            {
                null or IInstanceReferenceOperation or ILocalReferenceOperation or IParameterReferenceOperation => true,
                IFieldReferenceOperation field => IsSideEffectFree(field.Instance),
                _ => false,
            };

        private static PatternSyntax Pattern(ITypeSymbol caseType, string? variable)
        {
            var type = ParseTypeName(TypeNames.FullyQualified(caseType)).WithAdditionalAnnotations(Simplifier.Annotation);

            // `Shape.Circle =>` and `case Shape.Circle:` parse as constant patterns that bind to the type; emit the same tree.
            return variable is null
                ? ConstantPattern(ParseExpression(TypeNames.FullyQualified(caseType)).WithAdditionalAnnotations(Simplifier.Annotation))
                : DeclarationPattern(type, SingleVariableDesignation(ParsedIdentifier(variable)));
        }

        private ConvertedArm? FromLambda(MatchArm arm, IAnonymousFunctionOperation function, LambdaExpressionSyntax lambda)
        {
            if (function.Symbol.IsAsync || function.Symbol.Parameters is not [var parameter])
            {
                return null;
            }

            var references = lambda.Body
                .DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Where(id => id.Identifier.ValueText == parameter.Name
                    && SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(id, cancellationToken).Symbol, parameter))
                .ToList();
            var bodyNames = IdentifiersIn(lambda.Body).Where(n => n != parameter.Name);
            var variable = references.Count == 0 ? null : AvailableName(parameter.Name == "_" ? "value" : parameter.Name, bodyNames);
            var body = variable is null || variable == parameter.Name
                ? lambda.Body
                : lambda.Body.ReplaceNodes(references, (_, current) => current.WithIdentifier(ParsedIdentifier(variable).WithTriviaFrom(current.Identifier)));
            var pattern = Pattern(arm.CaseType, variable);

            return kind == MatchKind.Match
                ? MatchArmFromLambda(pattern, lambda.Body, body)
                : SwitchArmFromLambda(pattern, body);
        }

        /// <summary>A switch expression arm holds one expression: an expression body or a block that only returns one.</summary>
        private ConvertedArm? MatchArmFromLambda(PatternSyntax pattern, CSharpSyntaxNode originalBody, CSharpSyntaxNode body)
            => (originalBody, body) switch
            {
                (ExpressionSyntax original, ExpressionSyntax expression)
                    => new ConvertedArm(pattern, expression, semanticModel.GetTypeInfo(original, cancellationToken).Type, null),
                (BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } original }] }, BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } expression }] })
                    => new ConvertedArm(pattern, expression, semanticModel.GetTypeInfo(original, cancellationToken).Type, null),
                _ => null,
            };

        /// <summary>
        /// A <c>return</c> inside the lambda only left the lambda; inside a switch section it would leave the method.
        /// A trailing <c>return;</c> is dropped, any other one prevents the fix. Labels could clash, so they do too.
        /// </summary>
        private static ConvertedArm? SwitchArmFromLambda(PatternSyntax pattern, CSharpSyntaxNode body)
        {
            if (body is ExpressionSyntax expression)
            {
                return new ConvertedArm(pattern, null, null, [ExpressionStatement(expression.WithoutTrivia())]);
            }

            var statements = ((BlockSyntax)body).Statements.ToList();

            if (statements is [.., ReturnStatementSyntax { Expression: null }])
            {
                statements.RemoveAt(statements.Count - 1);
            }

            var escapes = statements
                .SelectMany(s => s.DescendantNodesAndSelf(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
                .Any(n => n is ReturnStatementSyntax or LabeledStatementSyntax);

            return escapes ? null : new ConvertedArm(pattern, null, null, statements);
        }

        private ConvertedArm FromCallable(MatchArm arm, ExpressionSyntax callable, ITypeSymbol? returnType)
        {
            var variable = AvailableName(arm.Parameter.Name, IdentifiersIn(callable));
            var call = InvocationExpression(
                callable.WithoutTrivia(),
                ArgumentList(SingletonSeparatedList(Argument(IdentifierName(ParsedIdentifier(variable))))));
            var pattern = Pattern(arm.CaseType, variable);

            return kind == MatchKind.Match
                ? new ConvertedArm(pattern, call, returnType, null)
                : new ConvertedArm(pattern, null, null, [ExpressionStatement(call)]);
        }

        /// <summary>
        /// The pattern variable must not clash with a local or parameter in scope at the call, nor capture a name the
        /// body already refers to. Lambda parameters may shadow such names; pattern variables may not.
        /// </summary>
        private static IEnumerable<string> IdentifiersIn(SyntaxNode node)
            => node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText);

        private string AvailableName(string baseName, IEnumerable<string> namesUsedInBody)
        {
            var forbidden = new HashSet<string>(namesUsedInBody, StringComparer.Ordinal);
            var name = Enumerable.Range(0, int.MaxValue)
                .Select(i => i == 0 ? baseName : $"{baseName}{i}")
                .First(candidate => !forbidden.Contains(candidate) && !IsInScope(candidate));
            return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? $"@{name}" : name;
        }

        private bool IsInScope(string name)
            => semanticModel.LookupSymbols(position, name: name).Any(s => s is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol);
    }
}
