using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Funcky.DiscriminatedUnion.Migration;

internal static class ClosedHierarchySupport
{
    /// <summary>
    /// <c>closed</c> needs C# 15 and the attributes the compiler emits for it. .NET 11 has them. Older target
    /// frameworks need a polyfill, which the user adds. The migration does not inject framework types.
    /// </summary>
    public static bool IsAvailable(Compilation compilation)
        => compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp15 }
            && compilation.GetTypeByMetadataName(WellKnownNames.IsClosedTypeAttribute) is not null
            && compilation.GetTypeByMetadataName(WellKnownNames.CompilerFeatureRequiredAttribute) is not null;
}
