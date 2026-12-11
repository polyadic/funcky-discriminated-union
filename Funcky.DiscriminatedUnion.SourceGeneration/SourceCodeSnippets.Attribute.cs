namespace Funcky.DiscriminatedUnion.SourceGeneration;

/* This part is shared with Funcky.DiscriminatedUnion.Migration, which links the parser. Keep it free of generator types. */
internal static partial class SourceCodeSnippets
{
    public const string AttributeFullName = "Funcky.DiscriminatedUnionAttribute";

    public static class AttributeProperties
    {
        public const string NonExhaustive = "NonExhaustive";
        public const string Flatten = "Flatten";
        public const string GeneratePartitionExtension = "GeneratePartitionExtension";
        public const string MatchResultTypeName = "MatchResultTypeName";
    }
}
