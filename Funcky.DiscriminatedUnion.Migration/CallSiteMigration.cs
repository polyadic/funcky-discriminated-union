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
        // Arguments in #if branches would lose their inactive alternatives.
        if (invocation.ContainsDirectives
            || semanticModel.GetOperation(invocation, cancellationToken) is not IInvocationOperation operation
            || MatchCall.Recognize(operation) is not { } call
            || call.Arms.Any(a => ContainsAnonymousType(a.CaseType))
            || Receiver(invocation, operation) is not { } receiver
            || IsInExpressionTree(operation))
        {
            return null;
        }

        var resultDiscarded = operation.Parent is IExpressionStatementOperation;

        // `_ = …` would assign to a local, parameter or member called `_` instead of discarding.
        if (call.Kind == MatchKind.Match && resultDiscarded && semanticModel.LookupSymbols(invocation.SpanStart, name: "_").Any())
        {
            return null;
        }

        var context = new ArmContext(call.Kind, semanticModel, invocation.SpanStart, cancellationToken);
        var arms = call.Arms.OrderBy(a => a.Parameter.Ordinal).DerivedFirst(a => a.CaseType).Select(context.Convert).ToList();

        if (arms.Any(a => a is null))
        {
            return null;
        }

        var newLine = EndOfLine(DocumentCleanup.DetectNewLine(root.SyntaxTree.GetText(cancellationToken)));
        return call.Kind == MatchKind.Match
            ? RewriteMatch(root, invocation, call, receiver, arms!, resultDiscarded, newLine)
            : RewriteSwitch(root, invocation, receiver, arms!, newLine);
    }

    /// <summary>
    /// Only calls on the union type itself: on a case type, the other arms could never match. Receivers inside a
    /// conditional access (<c>holder?.Shape.Match(…)</c>) would lose their null propagation.
    /// </summary>
    private static ExpressionSyntax? Receiver(InvocationExpressionSyntax invocation, IInvocationOperation operation)
        => operation.Instance switch
        {
            null => null,
            { Type: var type } when !SymbolEqualityComparer.Default.Equals(type, operation.TargetMethod.ContainingType) => null,
            var instance when instance.DescendantsAndSelf().OfType<IConditionalAccessInstanceOperation>().Any() => null,
            IInstanceReferenceOperation { IsImplicit: true } => ThisExpression(),
            _ => invocation.Expression is MemberAccessExpressionSyntax { Expression: not BaseExpressionSyntax and var expression }
                ? expression.WithoutTrivia()
                : null,
        };

    /// <summary>
    /// Expression trees cannot contain a <c>switch</c> expression. The lambda may be written out or come from a
    /// query clause, so this looks at the operations around the call rather than the syntax.
    /// </summary>
    private static bool IsInExpressionTree(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current.Type is INamedTypeSymbol { OriginalDefinition: var definition }
                && $"{definition.ContainingNamespace?.ToDisplayString()}.{definition.MetadataName}" == ExpressionTreeType)
            {
                return true;
            }
        }

        return false;
    }

    private static SyntaxNode? RewriteMatch(
        SyntaxNode root,
        InvocationExpressionSyntax invocation,
        MatchCall call,
        ExpressionSyntax receiver,
        IReadOnlyList<ConvertedArm> arms,
        bool resultDiscarded,
        SyntaxTrivia newLine)
    {
        // Match converted every handler result to TResult on its own. A switch expression would convert all arms to
        // their best common type instead (Match<object>(_ => 1, _ => 2d) would box 1 as a double), so every arm whose
        // type differs gets the conversion to TResult. That also gives target-typed arms such as `new()` their type.
        var needsCast = arms.Where(a => a.Expression is not ThrowExpressionSyntax && !SymbolEqualityComparer.Default.Equals(a.Type, call.ResultType)).ToList();

        if (arms.All(a => a.Expression is ThrowExpressionSyntax) || (needsCast.Count > 0 && ContainsAnonymousType(call.ResultType)))
        {
            return null;
        }

        var armList = SeparatedList<SwitchExpressionArmSyntax>(arms.SelectMany(a => new SyntaxNodeOrToken[]
        {
            SwitchExpressionArm(a.Pattern, needsCast.Contains(a) ? CastToResult(a.Expression!, call.ResultType) : a.Expression!.WithoutTrivia()),
            Token(SyntaxKind.CommaToken).WithTrailingTrivia(newLine),
        }));

        // The formatter keeps a switch expression on one line unless the line breaks are already there.
        ExpressionSyntax replacement = SwitchExpression(
            receiver.WithTrailingTrivia(Space),
            Token(SyntaxKind.SwitchKeyword),
            Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(newLine).WithTrailingTrivia(newLine),
            armList,
            Token(SyntaxKind.CloseBraceToken));

        if (NeedsParentheses(invocation))
        {
            replacement = ParenthesizedExpression(replacement);
        }

        // A discarded Match result (a statement, an expression-bodied void member, an Action lambda, a for iterator):
        // a switch expression is not a valid statement expression on its own.
        if (resultDiscarded)
        {
            replacement = AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, Discard(), replacement);
        }

        // Only the names the fix writes carry the simplifier annotation; the arm bodies are the user's code and stay as written.
        return root.ReplaceNode(invocation, replacement.WithTriviaFrom(invocation).WithAdditionalAnnotations(Formatter.Annotation));
    }

    private static CastExpressionSyntax CastToResult(ExpressionSyntax expression, ITypeSymbol resultType)
    {
        var type = ParseTypeName(resultType.ToDisplayString(CastFormat)).WithAdditionalAnnotations(Simplifier.Annotation);
        var operand = expression.WithoutTrivia();
        return CastExpression(type, IsPrimary(operand) ? operand : ParenthesizedExpression(operand));
    }

    /// <summary>Operands a cast can take without parentheses. Everything else, unary minus included, gets them.</summary>
    private static bool IsPrimary(ExpressionSyntax expression)
        => expression is IdentifierNameSyntax or GenericNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
            or ElementAccessExpressionSyntax or LiteralExpressionSyntax or ObjectCreationExpressionSyntax
            or ImplicitObjectCreationExpressionSyntax or ParenthesizedExpressionSyntax or ThisExpressionSyntax
            or DefaultExpressionSyntax or TypeOfExpressionSyntax or InterpolatedStringExpressionSyntax or TupleExpressionSyntax
            or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax;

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

    /// <summary>Anonymous types cannot be named, neither as a type argument nor on a containing type.</summary>
    private static bool ContainsAnonymousType(ITypeSymbol type)
        => type switch
        {
            { IsAnonymousType: true } => true,
            IArrayTypeSymbol array => ContainsAnonymousType(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsAnonymousType)
                || (named.ContainingType is { } containing && ContainsAnonymousType(containing)),
            _ => false,
        };

    private static SyntaxNode? RewriteSwitch(SyntaxNode root, InvocationExpressionSyntax invocation, ExpressionSyntax receiver, IReadOnlyList<ConvertedArm> arms, SyntaxTrivia newLine)
    {
        var sections = arms.Select(a => SwitchSection(
            SingletonList(Label(a.Pattern)),
            List(SectionStatements(a.Statements!, a.EndPointIsReachable))));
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
    /// any gets its own block. Otherwise two sections declaring the same name would clash. A handler that cannot
    /// complete normally (it throws) gets no <c>break</c>, which would be unreachable.
    /// </summary>
    private static IEnumerable<StatementSyntax> SectionStatements(IReadOnlyList<StatementSyntax> statements, bool endPointIsReachable)
    {
        IEnumerable<StatementSyntax> body = statements.Any(DeclaresVariables) ? [Block(statements)] : statements;
        return endPointIsReachable ? [.. body, BreakStatement()] : body;
    }

    private static bool DeclaresVariables(StatementSyntax statement)
        => statement is LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax
            || statement
                .DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or BlockSyntax or LocalFunctionStatementSyntax))
                .OfType<SingleVariableDesignationSyntax>()
                .Any();

    private sealed record ConvertedArm(
        PatternSyntax Pattern,
        ExpressionSyntax? Expression,
        ITypeSymbol? Type,
        IReadOnlyList<StatementSyntax>? Statements,
        bool EndPointIsReachable = true);

    private sealed class ArmContext(MatchKind kind, SemanticModel semanticModel, int position, CancellationToken cancellationToken)
    {
        public ConvertedArm? Convert(MatchArm arm)
            => arm.Handler switch
            {
                IDelegateCreationOperation { Target: IAnonymousFunctionOperation function } when function.Syntax is LambdaExpressionSyntax lambda
                    => FromLambda(arm, function, lambda),
                IDelegateCreationOperation { Target: IMethodReferenceOperation reference } when IsEquivalentAsCall(reference, arm.CaseType)
                    => FromCallable(arm, (ExpressionSyntax)reference.Syntax, reference.Method.ReturnType),
                var value when Unwrap(value) is var unwrapped && IsReadWithoutEffects(unwrapped)
                    => FromCallable(arm, (ExpressionSyntax)value.Syntax, unwrapped.Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? invoke.ReturnType : null),
                _ => null,
            };

        /// <summary>Implicit reference and identity conversions only; a user-defined conversion runs code and changes the type.</summary>
        private static IOperation Unwrap(IOperation operation)
            => operation is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false, Operand: var operand } ? Unwrap(operand) : operation;

        private static PatternSyntax Pattern(ITypeSymbol caseType, string? variable)
        {
            var type = ParseTypeName(TypeNames.FullyQualified(caseType)).WithAdditionalAnnotations(Simplifier.Annotation);

            // `Shape.Circle =>` and `case Shape.Circle:` parse as constant patterns that bind to the type; emit the same tree.
            return variable is null
                ? ConstantPattern(ParseExpression(TypeNames.FullyQualified(caseType)).WithAdditionalAnnotations(Simplifier.Annotation))
                : DeclarationPattern(type, SingleVariableDesignation(ParsedIdentifier(variable)));
        }

        private static IEnumerable<string> IdentifiersIn(SyntaxNode node)
            => node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText);

        /// <summary>
        /// Match evaluated every handler argument before it dispatched; a switch only evaluates the selected one.
        /// A delegate read from a local, a parameter or a field of <c>this</c> cannot fail or run code. A field of
        /// another object can throw when that object is null, and a static field can run a type initializer.
        /// </summary>
        private static bool IsReadWithoutEffects(IOperation operation)
            => operation is ILocalReferenceOperation or IParameterReferenceOperation
                || operation is IFieldReferenceOperation { Field.IsStatic: false, Instance: IInstanceReferenceOperation };

        /// <summary>
        /// A name in a <c>nameof</c>, or one that becomes the name of an anonymous type property or a tuple element,
        /// is observable. Renaming the variable behind it would change the program.
        /// </summary>
        private static bool IsNameObservable(IdentifierNameSyntax reference)
            => reference.Parent is AnonymousObjectMemberDeclaratorSyntax { NameEquals: null }
                || reference.Parent is ArgumentSyntax { NameColon: null, Parent: TupleExpressionSyntax }
                || reference.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

        /// <summary>Names a handler declares directly; names inside nested lambdas and local functions may shadow.</summary>
        private static IEnumerable<string> DeclaredNames(SyntaxNode body)
            => body.DescendantNodesAndSelf(n => n == body || n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Select(n => n switch
                {
                    VariableDeclaratorSyntax declarator => declarator.Identifier.ValueText,
                    SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
                    ForEachStatementSyntax forEach => forEach.Identifier.ValueText,
                    CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier.ValueText,
                    LocalFunctionStatementSyntax function => function.Identifier.ValueText,
                    _ => null,
                })
                .OfType<string>();

        /// <summary>
        /// A method group becomes a direct call. That is only the same when creating the delegate could not fail and
        /// did not copy a struct receiver, and when the call cannot bind to another overload than the delegate did.
        /// </summary>
        private bool IsEquivalentAsCall(IMethodReferenceOperation reference, ITypeSymbol caseType)
            => BindsToSameMethod(reference, caseType)
                && reference.Instance switch
                {
                    null or IInstanceReferenceOperation => true,
                    { Type.IsValueType: true } => false,
                    ILocalReferenceOperation or IParameterReferenceOperation => IsNotNull(reference.Instance),
                    _ => false,
                };

        /// <summary>
        /// Overload resolution for a call is not the one for a delegate conversion: an overload with an optional
        /// parameter, for example, only applies to the call. Bind <c>M(default(Case))</c> where the call will be.
        /// </summary>
        private bool BindsToSameMethod(IMethodReferenceOperation reference, ITypeSymbol caseType)
        {
            var probe = InvocationExpression(
                ((ExpressionSyntax)reference.Syntax).WithoutTrivia(),
                ArgumentList(SingletonSeparatedList(Argument(DefaultExpression(ParseTypeName(TypeNames.FullyQualified(caseType)))))));
            return SymbolEqualityComparer.Default.Equals(
                semanticModel.GetSpeculativeSymbolInfo(position, probe, SpeculativeBindingOption.BindAsExpression).Symbol,
                reference.Method);
        }

        /// <summary>
        /// Proven not null: by the nullable analysis, or a local that is only ever assigned a new object (the
        /// written-out <c>Partition</c> fills <c>new List&lt;…&gt;()</c> locals, also without nullable annotations).
        /// </summary>
        private bool IsNotNull(IOperation receiver)
        {
            if (semanticModel.GetTypeInfo(receiver.Syntax, cancellationToken).Nullability.FlowState == NullableFlowState.NotNull)
            {
                return true;
            }

            if (receiver is not ILocalReferenceOperation { Local: var local }
                || local.DeclaringSyntaxReferences is not [var declaration]
                || declaration.GetSyntax(cancellationToken) is not VariableDeclaratorSyntax { Initializer.Value: BaseObjectCreationExpressionSyntax } declarator
                || declarator.FirstAncestorOrSelf<MemberDeclarationSyntax>() is not { } member)
            {
                return false;
            }

            return !member.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(id => id.Identifier.ValueText == local.Name)
                .Any(id => IsWrittenTo(id) && SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(id, cancellationToken).Symbol, local));
        }

        private static bool IsWrittenTo(IdentifierNameSyntax identifier)
            => identifier.Parent switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left == identifier,
                ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None),
                RefExpressionSyntax => true,
                _ => false,
            };

        private ConvertedArm? FromLambda(MatchArm arm, IAnonymousFunctionOperation function, LambdaExpressionSyntax lambda)
        {
            if (function.Symbol.IsAsync || function.Symbol.Parameters is not [var parameter])
            {
                return null;
            }

            // A lambda may declare names that shadow enclosing locals; the switch arm or section it moves into may not.
            if (DeclaredNames(lambda.Body).Any(IsInScope))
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

            if (variable is not null && variable != parameter.Name && references.Any(IsNameObservable))
            {
                return null;
            }

            var body = variable is null || variable == parameter.Name
                ? lambda.Body
                : lambda.Body.ReplaceNodes(references, (_, current) => current.WithIdentifier(ParsedIdentifier(variable).WithTriviaFrom(current.Identifier)));
            var pattern = Pattern(arm.CaseType, variable);

            return kind == MatchKind.Match
                ? MatchArmFromLambda(pattern, lambda.Body, body)
                : SwitchArmFromLambda(pattern, lambda.Body, body);
        }

        /// <summary>A switch expression arm holds one expression: an expression body or a block that only returns one.</summary>
        private ConvertedArm? MatchArmFromLambda(PatternSyntax pattern, CSharpSyntaxNode originalBody, CSharpSyntaxNode body)
            => (originalBody, body) switch
            {
                (ExpressionSyntax original, ExpressionSyntax expression)
                    => new ConvertedArm(pattern, expression, NaturalType(original), null),
                (BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } original }] }, BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } expression }] })
                    => new ConvertedArm(pattern, expression, NaturalType(original), null),
                _ => null,
            };

        /// <summary>
        /// The type an arm has on its own. The semantic model reports the target's type for target-typed expressions
        /// such as <c>new()</c>, but in a switch arm they have none, so they count as untyped and get the cast.
        /// </summary>
        private ITypeSymbol? NaturalType(ExpressionSyntax expression)
            => expression is ImplicitObjectCreationExpressionSyntax or CollectionExpressionSyntax
                or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression }
                || (expression is ConditionalExpressionSyntax or SwitchExpressionSyntax && semanticModel.GetTypeInfo(expression, cancellationToken).Type is null)
                    ? null
                    : semanticModel.GetTypeInfo(expression, cancellationToken).Type;

        /// <summary>
        /// A <c>return</c> inside the lambda only left the lambda; inside a switch section it would leave the method.
        /// A trailing <c>return;</c> is dropped, any other one prevents the fix. Labels could clash, so they do too.
        /// </summary>
        private ConvertedArm? SwitchArmFromLambda(PatternSyntax pattern, CSharpSyntaxNode originalBody, CSharpSyntaxNode body)
        {
            switch (body)
            {
                case ThrowExpressionSyntax @throw:
                    return new ConvertedArm(pattern, null, null, [ThrowStatement(@throw.Expression.WithoutTrivia())], EndPointIsReachable: false);
                case ExpressionSyntax expression:
                    return new ConvertedArm(pattern, null, null, [ExpressionStatement(expression.WithoutTrivia())]);
            }

            var statements = ((BlockSyntax)body).Statements.ToList();
            var originalStatements = ((BlockSyntax)originalBody).Statements.ToList();

            if (statements is [.., ReturnStatementSyntax { Expression: null }])
            {
                statements.RemoveAt(statements.Count - 1);
                originalStatements.RemoveAt(originalStatements.Count - 1);
            }

            var escapes = statements
                .SelectMany(s => s.DescendantNodesAndSelf(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
                .Any(n => n is ReturnStatementSyntax or LabeledStatementSyntax);

            var endPointIsReachable = originalStatements.Count == 0
                || semanticModel.AnalyzeControlFlow(originalStatements[0], originalStatements[^1]) is not { Succeeded: true, EndPointIsReachable: false };

            return escapes ? null : new ConvertedArm(pattern, null, null, statements, endPointIsReachable);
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
        /// The pattern variable must not clash with a local, parameter or local function in scope at the call, nor
        /// capture a name the body already refers to. Lambda parameters may shadow such names; pattern variables may not.
        /// </summary>
        private string AvailableName(string baseName, IEnumerable<string> namesUsedInBody)
        {
            var forbidden = new HashSet<string>(namesUsedInBody, StringComparer.Ordinal);
            var name = Enumerable.Range(0, int.MaxValue)
                .Select(i => i == 0 ? baseName : $"{baseName}{i}")
                .First(candidate => !forbidden.Contains(candidate) && !IsInScope(candidate));
            return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? $"@{name}" : name;
        }

        private bool IsInScope(string name)
            => semanticModel.LookupSymbols(position, name: name)
                .Any(s => s is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction });
    }
}
