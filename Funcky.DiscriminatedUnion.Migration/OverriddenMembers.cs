namespace Funcky.DiscriminatedUnion.Migration;

/// <summary>
/// Whether hand-written code overrides the generated <c>Match</c> or <c>Switch</c>. The generator's overrides were
/// not sealed, so a subclass of a non-sealed case could override them again. The written-out member then has to stay
/// <c>virtual</c>; otherwise it is a plain method.
/// </summary>
internal sealed record OverriddenMembers(bool Match, bool Switch);
