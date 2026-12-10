using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Funcky.DiscriminatedUnion.Migration.Test;

/// <summary>
/// The declaration fix must not change behaviour. Applies the real fix to a scenario, compiles and runs the program
/// before and after (the generator stays installed, as it does in 1.3.0) and compares what it prints.
/// This covers what compiling alone cannot: <c>Flatten</c> dispatch order and the <c>[JsonDerivedType]</c> attributes.
/// </summary>
public sealed class BehaviourTest
{
    private const string Scenario =
        """
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Funcky;

        namespace Scenario;

        [DiscriminatedUnion(GeneratePartitionExtension = true)]
        [JsonPolymorphic]
        public abstract partial record Shape
        {
            public sealed partial record Circle(double Radius) : Shape;

            public sealed partial record Square(double Side) : Shape;
        }

        [DiscriminatedUnion(Flatten = true, MatchResultTypeName = "TOut", NonExhaustive = true)]
        public abstract partial record Node
        {
            public sealed partial record Keyword(string Value) : Node;

            public abstract partial record Literal : Node;

            public partial record Integer(int Value) : Literal;

            public sealed partial record Byte(int Value) : Integer(Value);
        }

        public static class Program
        {
            public static string Run()
            {
                var log = new List<string>();
                Shape[] shapes = [new Shape.Circle(1), new Shape.Square(2)];

                foreach (var shape in shapes)
                {
                    log.Add(shape.Match(circle: c => $"circle {c.Radius}", square: s => $"square {s.Side}"));
                    shape.Switch(circle: _ => log.Add("switch circle"), square: _ => log.Add("switch square"));
                }

                var (circles, squares) = shapes.Partition();
                log.Add($"partition {circles.Count}/{squares.Count}");
                log.Add(shapes.Partition(resultSelector: (c, s) => $"selector {c.Count + s.Count}"));

                var json = JsonSerializer.Serialize(shapes);
                log.Add(json);
                log.Add(string.Join(",", JsonSerializer.Deserialize<Shape[]>(json)!));

                Node[] nodes = [new Node.Keyword("k"), new Node.Integer(1), new Node.Byte(2)];
                foreach (var node in nodes)
                {
                    log.Add(node.Match(keyword: _ => "keyword", integer: _ => "integer", @byte: _ => "byte"));
                }

                try
                {
                    ((Shape)null!).Match(circle: _ => 0, square: _ => 0);
                }
                catch (Exception exception)
                {
                    log.Add(exception.GetType().Name);
                }

                return string.Join("\n", log);
            }
        }
        """;

    [Fact]
    public async Task FixedCodeBehavesLikeTheGeneratedCode()
    {
        using var workspace = new AdhocWorkspace();
        var before = CreateProject(workspace, Scenario);
        var after = await ApplyAllDeclarationFixesAsync(before);
        var fixedSource = (await after.Documents.Single().GetTextAsync()).ToString();

        Assert.Contains("closed partial record Shape", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("[DiscriminatedUnion", fixedSource, StringComparison.Ordinal);

        var expected = await RunAsync(before);
        var actual = await RunAsync(after);

        Assert.Equal(expected, actual);
        Assert.Contains("""{"$type":"Circle","Radius":1}""", actual, StringComparison.Ordinal);
        Assert.Contains("byte", actual, StringComparison.Ordinal);
    }

    private static async Task<Project> ApplyAllDeclarationFixesAsync(Project project)
    {
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new DeclarationMigrationAnalyzer());

        for (var iteration = 0; iteration < 10; iteration++)
        {
            var compilation = (await project.GetCompilationAsync())!;
            var diagnostic = (await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
                .FirstOrDefault(d => d.Id == Diagnostics.MigrateDeclaration.Id);

            if (diagnostic is null)
            {
                return project;
            }

            CodeAction? action = null;
            var document = project.GetDocument(diagnostic.Location.SourceTree)!;
            await new DeclarationMigrationCodeFix().RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => action ??= a, CancellationToken.None));
            var operations = await action!.GetOperationsAsync(CancellationToken.None);
            project = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetProject(project.Id)!;
        }

        throw new InvalidOperationException("The declaration fix did not converge.");
    }

    private static Project CreateProject(AdhocWorkspace workspace, string source)
    {
        var projectId = ProjectId.CreateNewId();
        var references = Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll")
            .Where(IsManagedAssembly)
            .Select(path => MetadataReference.CreateFromFile(path));
        var solution = workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(
                projectId,
                VersionStamp.Default,
                name: "Scenario",
                assemblyName: $"Scenario{Guid.NewGuid():N}",
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
                parseOptions: new CSharpParseOptions(LanguageVersion.CSharp15),
                metadataReferences: references,
                analyzerReferences: [GeneratorReference.Create()]))
            .AddDocument(DocumentId.CreateNewId(projectId), "Scenario.cs", source);
        return solution.GetProject(projectId)!;
    }

    private static async Task<string> RunAsync(Project project)
    {
        var compilation = (await project.GetCompilationAsync())!;
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning));

        stream.Position = 0;
        var context = new AssemblyLoadContext(project.AssemblyName, isCollectible: true);
        try
        {
            var program = context.LoadFromStream(stream).GetType("Scenario.Program")!;
            return (string)program.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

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
