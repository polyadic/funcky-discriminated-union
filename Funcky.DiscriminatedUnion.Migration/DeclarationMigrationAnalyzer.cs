using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Funcky.DiscriminatedUnion.Migration;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeclarationMigrationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.MigrateDeclaration];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (context.Compilation is not CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp15 }
            || context.Compilation.GetTypeByMetadataName(WellKnownNames.DiscriminatedUnionAttribute) is not { } attributeType)
        {
            return;
        }

        context.RegisterSymbolAction(symbolContext => AnalyzeNamedType(symbolContext, attributeType), SymbolKind.NamedType);
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, INamedTypeSymbol attributeType)
    {
        var type = (INamedTypeSymbol)context.Symbol;

        if (type.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeType)) is { ApplicationSyntaxReference: { } attributeReference }
            && attributeReference.GetSyntax(context.CancellationToken).FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } declaration)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.MigrateDeclaration, declaration.Identifier.GetLocation(), type.Name));
        }
    }
}
