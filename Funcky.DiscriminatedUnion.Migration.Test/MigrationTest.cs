using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace Funcky.DiscriminatedUnion.Migration.Test;

/// <summary>
/// Runs the real generator next to the analyzer, so the source before the fix compiles exactly as it did with
/// Funcky.DiscriminatedUnion, and the source after the fix proves the written-out members replace the generated ones.
/// Compiler warnings are verified too: a non-exhaustive switch or a hidden member fails the test.
/// </summary>
internal sealed class MigrationTest<TAnalyzer, TCodeFix> : CSharpCodeFixTest<TAnalyzer, TCodeFix, DefaultVerifier>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TCodeFix : CodeFixProvider, new()
{
    public MigrationTest(LanguageVersion languageVersion = LanguageVersion.CSharp15)
    {
        LanguageVersion = languageVersion;
        ReferenceAssemblies = TestReferenceAssemblies.Net110;
        CompilerDiagnostics = CompilerDiagnostics.Warnings;

        // Not GetSourceGenerators(): that only feeds the framework's own compilation, and code fixes would not see
        // the generated attribute. Like the IDE, the workspace runs the generator itself.
        SolutionTransforms.Add((solution, projectId) => solution.AddAnalyzerReference(projectId, GeneratorReference.Create()));

        // Explicit: the fixed state's expected diagnostics are exactly what the test lists, nothing inherited.
        FixedState.InheritanceMode = StateInheritanceMode.Explicit;
        FixedState.MarkupHandling = MarkupMode.Allow;
    }

    public LanguageVersion LanguageVersion { get; }

    protected override ParseOptions CreateParseOptions()
        => ((CSharpParseOptions)base.CreateParseOptions()).WithLanguageVersion(LanguageVersion);

    /// <summary>The testing framework enables documentation diagnostics; the test sources are not public API.</summary>
    protected override CompilationOptions CreateCompilationOptions()
        => base.CreateCompilationOptions()
            .WithSpecificDiagnosticOptions([new KeyValuePair<string, ReportDiagnostic>("CS1591", ReportDiagnostic.Suppress)]);
}

internal static class TestReferenceAssemblies
{
    /// <summary>Microsoft.CodeAnalysis.Testing 1.1.4 has no .NET 11 entry yet.</summary>
    public static readonly ReferenceAssemblies Net110 = new(
        "net11.0",
        new PackageIdentity("Microsoft.NETCore.App.Ref", "11.0.0"),
        Path.Combine("ref", "net11.0"));

    /// <summary>netstandard2.0 has neither IsClosedTypeAttribute nor CompilerFeatureRequiredAttribute.</summary>
    public static readonly ReferenceAssemblies NetStandard20 = ReferenceAssemblies.NetStandard.NetStandard20;
}
