# Funcky Discriminated Unions
A source generator that generates `Match` methods for all your discriminated unions needs. ✨

> [!IMPORTANT]
> **This generator is retired.** C# has native `union` types and `closed` hierarchies since .NET 11, which cover what
> `[DiscriminatedUnion]` generated. Funcky.DiscriminatedUnion retired together with the Funcky 4.0.0 release: 1.3.0 is
> the final version, it stays on NuGet and receives no further changes, and the repository is archived.
> 1.3.0 brings code fixes that migrate your unions and their callers to closed hierarchies, see
> [Migrating to closed hierarchies](#migrating-to-closed-hierarchies).
> Details and discussion: [polyadic/funcky#900](https://github.com/polyadic/funcky/issues/900).

[![NuGet Version](https://img.shields.io/nuget/v/Funcky.DiscriminatedUnion)](https://www.nuget.org/packages/Funcky.DiscriminatedUnion)
[![Build](https://github.com/polyadic/funcky-discriminated-union/workflows/Build/badge.svg)](https://github.com/polyadic/funcky-discriminated-union/actions?query=workflow%3ABuild)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-green)](https://raw.githubusercontent.com/polyadic/funcky-discriminated-union/main/license-mit.txt)
[![Licence: Apache](https://img.shields.io/badge/licence-Apache-green)](https://raw.githubusercontent.com/polyadic/funcky-discriminated-union/main/license-apache.txt)

## Migrating to closed hierarchies
Version 1.3.0 ships a migration analyzer next to the generator. With the .NET 11 SDK (11.0.100 or later, or a Visual
Studio with the same compiler) and C# 15, every `[DiscriminatedUnion]` gets the suggestion **FDU0001**. Its code fix:

* removes `[DiscriminatedUnion]` and declares the type `closed` instead of `abstract`
  (with `Flatten`, abstract types between the union and its variants become `closed` too, so a `switch` stays exhaustive),
* writes `Match` and `Switch` into the type as `switch` over the closed hierarchy, with the same signatures,
  visibility (`NonExhaustive`) and type parameter name (`MatchResultTypeName`) as before; they stay `virtual` if
  your own code overrides them,
* writes the `Partition` extension if you used `GeneratePartitionExtension`,
* writes the `[JsonDerivedType]` attributes the generator added for you. Without them, serializing the missing cases
  would compile but fail at runtime.

Callers keep compiling and the behaviour does not change. Apply it with the lightbulb (Fix all in solution works too),
or from the command line:

```sh
dotnet format analyzers --diagnostics FDU0001 --severity info
```

FDU0001 is reported without a fix where the fix cannot see the whole union: when `#if` decides about the attribute
or a case, and in a multi-targeting project while one of its target frameworks does not support `closed`
(see below). With `Flatten`, an abstract type without any concrete case blocks the fix too: a `switch` over the
closed base would still expect an arm for it.

### Call sites
Once a type is closed, every call to its `Match` or `Switch` gets the suggestion **FDU0002**. Its code fix turns
`Match` into a `switch` expression and `Switch` into a `switch` statement:

```cs
var area = shape.Match(
    circle: c => Math.PI * c.Radius * c.Radius,
    rectangle: r => r.Width * r.Height);

// becomes
var area = shape switch
{
    Shape.Circle c => Math.PI * c.Radius * c.Radius,
    Shape.Rectangle r => r.Width * r.Height,
};
```

Positional arguments, method groups (`rectangle: Area` becomes `Shape.Rectangle rectangle => Area(rectangle)`),
delegates in locals, parameters and fields of `this`, unused lambda parameters (a type pattern), clashing names
(renamed), `Flatten` (derived cases first), nested calls, discarded results (`_ = …`) and a result type that differs
from the arms (each arm gets a cast to it, as `Match` converted each handler) are handled.

Where the result would not be equivalent, FDU0002 is reported without a fix and you rewrite the call by hand:

* a `Match` lambda with more than a `return`, a `Switch` lambda that returns early, `async` lambdas,
* handlers `Match` evaluated up front but a `switch` would not: a field of another object or a static field, a
  method group on a receiver that may be `null` or is a struct, or one a direct call would resolve differently,
  a user-defined conversion,
* lambdas that declare names an enclosing scope already uses, or whose parameter would need a rename that changes
  a `nameof` or an inferred tuple or anonymous type member name,
* calls on a case type instead of the union, in a `?.` chain, with `#if` inside the arguments, inside expression trees
  (also from query syntax), where `_` names a variable, or on a union with anonymous type arguments.

A `Match` that does not take every case, and the `Match` of an empty union, are not reported at all.

One behaviour changes on purpose: on a `null` receiver, `Match` and `Switch` threw a `NullReferenceException`.
A `switch` expression throws a `SwitchExpressionException`, and a `switch` statement does nothing. With nullable
reference types enabled, the compiler warns about such receivers.

```sh
dotnet format analyzers --diagnostics FDU0002 --severity info
```

Run FDU0001 first, then FDU0002. Once nothing calls the migrated `Match` and `Switch` any more, delete them and
remove the package reference.

### Older target frameworks
`closed` needs the attribute `System.Runtime.CompilerServices.IsClosedTypeAttribute`, which .NET 11 provides. When you
target an older framework with `LangVersion` 15, FDU0001 is still reported but the fix is only offered once the
compiler finds the attribute. Add this polyfill to your project:

```cs
namespace System.Runtime.CompilerServices
{
#if !NET11_0_OR_GREATER
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    internal sealed class IsClosedTypeAttribute : Attribute { }
#endif

#if !NET7_0_OR_GREATER
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute(string featureName) : Attribute
    {
        public string FeatureName { get; } = featureName;

        public bool IsOptional { get; set; }
    }
#endif
}
```

Consumers of a library with closed types still compile with older compilers; they just don't get exhaustiveness checks.

## Installation
Add `<PackageReference Include="Funcky.DiscriminatedUnion" Version="..." PrivateAssets="all" />` to your project file.

## Usage
Apply the `[DiscriminatedUnion]` to an abstract class (or record) with nested types representing the variants.

## Example
```cs
using Funcky;

var result = Result<int>.Ok(42);
var resultOrFallback = result.Match(ok: ok => ok.Value, error: _ => 0);

[DiscriminatedUnion]
public abstract partial record Result<T>
    where T : notnull
{
    public sealed partial record Ok(T Value) : Result<T>;

    public sealed partial record Error(Exception Exception) : Result<T>;
}
```

## Minimum Required Versions
* Visual Studio 2022
* Roslyn 4.0.0
* .NET 6

## Settings
The attribute allows configuration of some aspects of source generation.

### `NonExhaustive`
The auto-generated `Match` and `Switch` methods are public by default.
When `NonExhaustive` is set to `true`, these methods are generated with `internal` visibility instead.

### `MatchResultTypeName`
The auto-generated `Match` method uses a generic type for the result. This type is named `TResult` by default.
This can cause conflict with generic types on the discriminated union itself. Use `MatchResultTypeName` to set a custom name for this type.

```cs
using Funcky;

[DiscriminatedUnion(MatchResultTypeName = "TMatchResult")]
public abstract partial record Result<TResult> { ... }

// Generated code
partial record Result<TResult>
{
    public abstract TMatchResult Match<TMatchResult>(...);

    ...
}
```

### `Flatten`
The auto-generated `Match` and `Switch` methods only accept one level of inheritance by default.
Set `Flatten` to `true` to include arbitrarily deep inherited types in these methods.

```cs
using Funcky;

SyntaxNode node = ...;
var nodeAsString = node.Match(
    keyword: keyword => keyword.Value,
    integer: integer => integer.Value.ToString(),
    double: @double => @double.Value.ToString());

[DiscriminatedUnion(Flatten = true)]
public abstract partial record SyntaxNode
{
    public sealed partial record Keyword(string Value) : SyntaxNode;

    public abstract partial record Literal : SyntaxNode;

    public abstract partial record Number : Literal;

    public sealed partial record Integer(int Value) : Number;

    public sealed partial record Double(double Value) : Number;
}
```

### `[JsonPolymorphic]`
System.Text.Json adds support for [serializing derived classes][json-polymorphism-docs] starting with .NET 7.
This generator supports this feature by generating the required `[JsonDerivedType]` attributes for you.

All missing `[JsonDerivedType]` attributes are generated if at least one `[JsonDerivedType]` or `[JsonPolymorphic]`
attribute is specified.

```cs
using Funcky;
using System.Text.Serialization;

[DiscriminatedUnion]
[JsonPolymorphic]
public abstract partial record Shape
{
    public sealed partial record Rectangle(double Width, double Length) : Shape;

    public sealed partial record Circle(double Radius) : Shape;

    public sealed partial record EquilateralTriangle(double SideLength) : Shape;
}
```

<details>

<summary>Generated code</summary>

```cs
using System.Text.Serialization;

[JsonDerivedType(typeof(Rectangle), typeDiscriminator: nameof(Rectangle))]
[JsonDerivedType(typeof(Circle), typeDiscriminator: nameof(Circle))]
[JsonDerivedType(typeof(EquilateralTriangle), typeDiscriminator: nameof(EquilateralTriangle))]
partial record Shape
{
    // ...
}
```

</details>

### `GeneratePartitionExtension`
Set `GeneratePartitionExtension` to true to auto-generate partition methods for `IEnumerable<T>` of your type.

```cs
using Funcky;
using System.Text.Serialization;

[DiscriminatedUnion(GeneratePartitionExtension = true)]
public abstract partial record Result
{
    public sealed partial record Ok() : Result;

    public sealed partial record Warning(string Message) : Result;

    public sealed partial record Error(string Message) : Result;
}
```

<details>

<summary>Usage</summary>

```cs
var results = new Result[] { new Result.Ok(), /* ... */ }

// N-Tuple extension method:
var (oks, warnings, errors) = results.Partition();

// Extension method with result selector:
var warningAndErrorCount = results.Partition(resultSelector: (_, warnings, errors) => warnings.Count + errors.Count);
```

</details>

[json-polymorphism-docs]: https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/polymorphism
