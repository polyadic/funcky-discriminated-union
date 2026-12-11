# Changelog
## 1.3.0
This is the final release. It helps you migrate to the closed hierarchies of C# 15.
* Add the analyzer FDU0001 with a code fix that migrates a `[DiscriminatedUnion]` declaration to a `closed` hierarchy.
  It writes `Match`, `Switch`, the `Partition` extension and the `[JsonDerivedType]` attributes the generator added into
  your source, so your code keeps compiling and behaves the same. See [Migrating to closed hierarchies](readme.md#migrating-to-closed-hierarchies).
* Add the analyzer FDU0002 with a code fix that rewrites `Match` calls on a closed hierarchy into `switch` expressions
  and `Switch` calls into `switch` statements. Calls the fix cannot rewrite equivalently are reported without a fix.
* The analyzer only loads with the .NET 11 SDK (Roslyn 5.12) or later. The generator itself is unchanged and keeps working
  with older SDKs and Visual Studio versions.

## 1.2.2
* Announce the retirement of this generator: C# gets native union types with .NET 11, and Funcky.DiscriminatedUnion is retired
  together with Funcky 4.0.0. See [polyadic/funcky#900](https://github.com/polyadic/funcky/issues/900). No functional changes.

## 1.2.1
* Fix `IEnumerable<YourType>` between the `<c>` tags

## 1.2.0
* Add the `GeneratePartitionExtension` option to enable generation of a specialized `Partition` method.

## 1.1.0
* Add support for generating `[JsonDerivedType]` attributes.

## 1.0.0
* Re-release of 0.1.0

## 0.1.0
* Initial release
