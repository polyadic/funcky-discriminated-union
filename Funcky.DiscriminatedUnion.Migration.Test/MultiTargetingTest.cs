using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Funcky.DiscriminatedUnion.Migration.Test;

/// <summary>
/// A multi-targeting project compiles the same file once per target framework; the IDE links those documents.
/// The declaration fix changes the file for every target, so it is only offered when all of them support <c>closed</c>.
/// </summary>
public sealed class MultiTargetingTest
{
    private const string FilePath = @"C:\Shapes\Shape.cs";

    private const string Source =
        """
        [Funcky.DiscriminatedUnion]
        public abstract partial record Shape
        {
            public sealed partial record Circle(double Radius) : Shape;
        }
        """;

    [Theory]
    [InlineData(LanguageVersion.CSharp15, true)]
    [InlineData(LanguageVersion.CSharp12, false)]
    public async Task OffersTheFixOnlyWhenEveryLinkedTargetSupportsClosed(LanguageVersion otherTarget, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var solution = AddProject(workspace.CurrentSolution, "net11.0", LanguageVersion.CSharp15, out var net11);
        solution = AddProject(solution, "other", otherTarget, out _);
        var document = solution.GetProject(net11)!.Documents.Single();

        Assert.Single(document.GetLinkedDocumentIds());

        var compilation = (await document.Project.GetCompilationAsync())!;
        var diagnostic = (await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new DeclarationMigrationAnalyzer())).GetAnalyzerDiagnosticsAsync())
            .Single(d => d.Id == Diagnostics.MigrateDeclaration.Id);

        var actions = new List<CodeAction>();
        await new DeclarationMigrationCodeFix().RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None));

        Assert.Equal(offered, actions.Count == 1);
    }

    private static Solution AddProject(Solution solution, string name, LanguageVersion languageVersion, out ProjectId projectId)
    {
        projectId = ProjectId.CreateNewId(name);
        return solution
            .AddProject(ProjectInfo.Create(
                projectId,
                VersionStamp.Default,
                name,
                assemblyName: $"Shapes.{name}",
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                parseOptions: new CSharpParseOptions(languageVersion),
                metadataReferences: RuntimeReferences(),
                analyzerReferences: [GeneratorReference.Create()]))
            .AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(projectId), "Shape.cs", loader: TextLoader.From(TextAndVersion.Create(Microsoft.CodeAnalysis.Text.SourceText.From(Source), VersionStamp.Default)), filePath: FilePath));
    }

    private static IEnumerable<MetadataReference> RuntimeReferences()
        => Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll")
            .Where(IsManagedAssembly)
            .Select(path => MetadataReference.CreateFromFile(path));

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            _ = AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
