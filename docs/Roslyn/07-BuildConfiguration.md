---
title: Build configuration
description: Use the Roslyn and C# version constants, and configure the attributes and the warnings of the helpers.
---

## Roslyn and C# version constants

Before the compilation, the package reads the version of the `Microsoft.CodeAnalysis` assembly that the project compiles against and defines constants for it, so the same code can target several versions of Roslyn:

| Constant | Defined when the Roslyn version is at least |
| --- | --- |
| `ROSLYN_<version>_OR_GREATER`, such as `ROSLYN_4_8_OR_GREATER` or `ROSLYN_4_9_2_OR_GREATER` | That version, for the Roslyn releases from 1.0 to 5.13. |
| `CSHARP9_OR_GREATER` | 3.7 |
| `CSHARP10_OR_GREATER` | 4.0 |
| `CSHARP11_OR_GREATER` | 4.4 |
| `CSHARP12_OR_GREATER` | 4.8 |
| `CSHARP13_OR_GREATER` | 4.12 |
| `CSHARP14_OR_GREATER` | 5.0 |
| `CSHARP15_OR_GREATER` | 5.12 |
| `ROSLYN_WORKSPACES` | Any version, when the project references `Microsoft.CodeAnalysis.Workspaces`. |

Use them in `#if` directives around the code that calls newer APIs. The `CSHARP*` constants say which C# versions the referenced compiler APIs know, such as `LanguageVersion.CSharp12`, not the C# version of your project.

The compiler that runs the analyzer can be newer than the one of the constants. To test the C# version of the analyzed code, use the methods such as `GetCSharpLanguageVersion().IsCSharp15OrGreater()`: they compare the number of the version, so they work whatever the Roslyn version that the project references. `LanguageVersion.Preview` is greater than all the versions.

The version is the one of the resolved references, so the constants are also right when another package or project brings Roslyn, with central package management, or when NuGet resolves a floating version or a higher version than the requested one.

To define the constants yourself, disable this feature:

```xml
<PropertyGroup>
  <MeziantouFrameworkRoslynDefineConstants>false</MeziantouFrameworkRoslynDefineConstants>
</PropertyGroup>
```

## Embedded types

All the types of the package are marked with `[Microsoft.CodeAnalysis.Embedded]`, so the compiler hides them from the other assemblies. Two assemblies that use the package and see each other's internals through `[InternalsVisibleTo]` do not get `CS0436` warnings about duplicate types.

The package declares `Microsoft.CodeAnalysis.EmbeddedAttribute` as an `internal sealed partial class` without any attribute, so it merges with the declarations that other source generators or packages emit. If your project declares the attribute in a way that conflicts, define one of these constants:

| Constant | Effect |
| --- | --- |
| `MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE_DECLARATION` | The types are still marked as embedded, but the project must declare the attribute. |
| `MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE` | Neither declares the attribute nor marks the types with it. |

```xml
<PropertyGroup>
  <DefineConstants>$(DefineConstants);MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE_DECLARATION</DefineConstants>
</PropertyGroup>
```

## Nullable attributes

The helpers use `NotNullWhenAttribute` and `NotNullIfNotNullAttribute`, which .NET Standard 2.0 and .NET Framework do not have. The package declares them as `internal` embedded types for these target frameworks. If your project declares them too, for example with a polyfill package, define `MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_NULLABLE_ATTRIBUTES`:

```xml
<PropertyGroup>
  <DefineConstants>$(DefineConstants);MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_NULLABLE_ATTRIBUTES</DefineConstants>
</PropertyGroup>
```

## Compiler warnings

The helper files suppress all the compiler warnings, so they do not add warnings to your build, whatever its rules. Define `MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS` to report them:

```xml
<PropertyGroup>
  <DefineConstants>$(DefineConstants);MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS</DefineConstants>
</PropertyGroup>
```

## Language version

The helpers need C# 13 or later. When `LangVersion` is lower, the build reports the error `MFROSLYN001`: set the property to `13` or later, or to `latest`.
