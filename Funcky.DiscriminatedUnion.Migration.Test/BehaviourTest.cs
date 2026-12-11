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

                return string.Join("\n", log);
            }

            public static string Null()
            {
                var log = new List<string>();
                Shape shape = null!;

                try
                {
                    shape.Match(circle: _ => 0, square: _ => 0);
                    log.Add("Match: no exception");
                }
                catch (Exception exception)
                {
                    log.Add($"Match: {exception.GetType().Name}");
                }

                try
                {
                    shape.Switch(circle: _ => { }, square: _ => { });
                    log.Add("Switch: no exception");
                }
                catch (Exception exception)
                {
                    log.Add($"Switch: {exception.GetType().Name}");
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
        var declarationsMigrated = await ApplyAllFixesAsync(before, new DeclarationMigrationAnalyzer(), new DeclarationMigrationCodeFix());
        var callSitesMigrated = await ApplyAllFixesAsync(declarationsMigrated, new CallSiteMigrationAnalyzer(), new CallSiteMigrationCodeFix());
        var declarationsSource = await SourceOf(declarationsMigrated);
        var callSitesSource = await SourceOf(callSitesMigrated);

        Assert.Contains("closed partial record Shape", declarationsSource, StringComparison.Ordinal);
        Assert.DoesNotContain("[DiscriminatedUnion", declarationsSource, StringComparison.Ordinal);
        Assert.DoesNotContain(".Match(", callSitesSource, StringComparison.Ordinal);
        Assert.DoesNotContain(".Switch(", callSitesSource, StringComparison.Ordinal);

        var expected = await RunAsync(before, "Run");
        Assert.Equal(expected, await RunAsync(declarationsMigrated, "Run"));
        Assert.Equal(expected, await RunAsync(callSitesMigrated, "Run"));
        Assert.Contains("""{"$type":"Circle","Radius":1}""", expected, StringComparison.Ordinal);
        Assert.Contains("byte", expected, StringComparison.Ordinal);
    }

    /// <summary>
    /// The one difference, by design (polyadic/funcky#1083): a null receiver. Match and Switch threw a
    /// NullReferenceException. A switch expression throws a SwitchExpressionException, a switch statement does nothing.
    /// </summary>
    [Fact]
    public async Task NullReceiversOnlyChangeOnceCallSitesAreRewritten()
    {
        using var workspace = new AdhocWorkspace();
        var before = CreateProject(workspace, Scenario);
        var declarationsMigrated = await ApplyAllFixesAsync(before, new DeclarationMigrationAnalyzer(), new DeclarationMigrationCodeFix());
        var callSitesMigrated = await ApplyAllFixesAsync(declarationsMigrated, new CallSiteMigrationAnalyzer(), new CallSiteMigrationCodeFix());

        const string threw = "Match: NullReferenceException\nSwitch: NullReferenceException";
        Assert.Equal(threw, await RunAsync(before, "Null"));
        Assert.Equal(threw, await RunAsync(declarationsMigrated, "Null"));
        Assert.Equal("Match: SwitchExpressionException\nSwitch: no exception", await RunAsync(callSitesMigrated, "Null"));
    }

    private static async Task<string> SourceOf(Project project) => (await project.Documents.Single().GetTextAsync()).ToString();

    private static async Task<Project> ApplyAllFixesAsync(Project project, DiagnosticAnalyzer analyzer, CodeFixProvider codeFix)
    {
        var analyzers = ImmutableArray.Create(analyzer);

        for (var iteration = 0; iteration < 50; iteration++)
        {
            var compilation = (await project.GetCompilationAsync())!;
            var diagnostic = (await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
                .FirstOrDefault(d => codeFix.FixableDiagnosticIds.Contains(d.Id));

            if (diagnostic is null)
            {
                return project;
            }

            CodeAction? action = null;
            var document = project.GetDocument(diagnostic.Location.SourceTree)!;
            await codeFix.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => action ??= a, CancellationToken.None));
            Assert.True(action is not null, $"No fix offered for {diagnostic}");
            var operations = await action.GetOperationsAsync(CancellationToken.None);
            project = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetProject(project.Id)!;
        }

        throw new InvalidOperationException("The fix did not converge.");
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

    private static async Task<string> RunAsync(Project project, string method)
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
            return (string)program.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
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
