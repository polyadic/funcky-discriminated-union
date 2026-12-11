using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Funcky.DiscriminatedUnion.Migration;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallSiteMigrationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.MigrateCallSite];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (compilationContext.Compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp15 })
            {
                compilationContext.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
            }
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        if (MatchCall.Recognize((IInvocationOperation)context.Operation) is { } call
            && call.Invocation.Syntax is InvocationExpressionSyntax invocation)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.MigrateCallSite,
                MethodName(invocation).GetLocation(),
                call.Invocation.TargetMethod.Name,
                call.Union.Name,
                call.Kind == MatchKind.Match ? "expression" : "statement"));
        }
    }

    private static SyntaxNode MethodName(InvocationExpressionSyntax invocation)
        => invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name,
            var expression => expression,
        };
}
