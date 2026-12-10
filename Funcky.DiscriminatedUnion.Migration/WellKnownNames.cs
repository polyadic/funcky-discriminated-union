namespace Funcky.DiscriminatedUnion.Migration;

internal static class WellKnownNames
{
    public const string DiscriminatedUnionAttribute = "Funcky.DiscriminatedUnionAttribute";

    /// <summary>The generator adds all union members in one file with this hint name, next to the attribute file.</summary>
    public const string GeneratedUnionMembersHintName = "DiscriminatedUnionGenerator.g.cs";

    public const string GeneratorAssemblyName = "Funcky.DiscriminatedUnion.SourceGeneration";

    public const string IsClosedTypeAttribute = "System.Runtime.CompilerServices.IsClosedTypeAttribute";

    public const string CompilerFeatureRequiredAttribute = "System.Runtime.CompilerServices.CompilerFeatureRequiredAttribute";
}
