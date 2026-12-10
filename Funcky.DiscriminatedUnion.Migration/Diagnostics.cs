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

    public static readonly DiagnosticDescriptor MigrateCallSite = new(
        id: "FDU0002",
        title: "Replace Match/Switch with a switch",
        messageFormat: "'{0}' on the closed hierarchy '{1}' can be replaced with a switch {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: Descriptions.MigrateCallSite,
        helpLinkUri: HelpLink);

    private static class Descriptions
    {
        public const string MigrateCallSite =
            "C# 15 checks a switch over a closed hierarchy for exhaustiveness, so Match and Switch are no longer needed. "
            + "The code fix rewrites the call where the result is equivalent; otherwise rewrite it by hand.";

        public const string MigrateDeclaration =
            "Funcky.DiscriminatedUnion is retired. C# 15 supports closed hierarchies natively. "
            + "The code fix declares the type closed and writes the members the generator produced into the source.";
    }
}
