using Microsoft.CodeAnalysis;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class Diagnostics
{
    public const string Category = "Migration";

    public const string HelpLink = "https://github.com/polyadic/funcky-discriminated-union#migrating-to-closed-hierarchies";

    public static readonly DiagnosticDescriptor MigrateDeclaration = new(
        id: "FDU0001",
        title: "Migrate [DiscriminatedUnion] to a closed hierarchy",
        messageFormat: "'{0}' can be migrated from [DiscriminatedUnion] to a closed hierarchy",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: Descriptions.MigrateDeclaration,
        helpLinkUri: HelpLink);

    private static class Descriptions
    {
        public const string MigrateDeclaration =
            "Funcky.DiscriminatedUnion is retired. C# 15 supports closed hierarchies natively. "
            + "The code fix declares the type closed and writes the members the generator produced into the source.";
    }
}
