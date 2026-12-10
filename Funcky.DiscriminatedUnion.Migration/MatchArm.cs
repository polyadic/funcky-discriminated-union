using Microsoft.CodeAnalysis;

namespace Funcky.DiscriminatedUnion.Migration;

/// <summary>One argument of a <c>Match</c>/<c>Switch</c> call: the case it handles and the delegate that handles it.</summary>
internal sealed record MatchArm(ITypeSymbol CaseType, IParameterSymbol Parameter, IOperation Handler);
