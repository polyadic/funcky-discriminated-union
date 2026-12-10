using System.Reflection;
using Funcky.DiscriminatedUnion.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Funcky.DiscriminatedUnion.Migration.Test;

/// <summary>Adds the generator to a workspace project, so its compilation contains the generated code like in the IDE.</summary>
internal static class GeneratorReference
{
    public static AnalyzerReference Create()
        => new AnalyzerFileReference(typeof(DiscriminatedUnionGenerator).Assembly.Location, Loader.Instance);

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public static readonly Loader Instance = new();

        public void AddDependencyLocation(string fullPath)
        {
        }

        public Assembly LoadFromPath(string fullPath) => typeof(DiscriminatedUnionGenerator).Assembly;
    }
}
