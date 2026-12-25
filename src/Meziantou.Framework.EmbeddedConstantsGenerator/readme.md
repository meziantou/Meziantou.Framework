# Meziantou.Framework.EmbeddedConstantsGenerator

Generate a static partial class that exposes selected files as text and byte constants.

## Installation

```bash
dotnet package add Meziantou.Framework.EmbeddedConstantsGenerator
```

## Usage

```xml
<PropertyGroup>
  <EmbeddedConstantsNamespace>MyApp.Generated</EmbeddedConstantsNamespace>
  <EmbeddedConstantsClassName>EmbeddedFiles</EmbeddedConstantsClassName>
</PropertyGroup>

<ItemGroup>
  <EmbeddedConstant Include="Assets\hello.txt" Kind="Text" />
  <EmbeddedConstant Include="Assets\logo.bin" Kind="Binary" />
  <EmbeddedConstant Include="Assets\config.json"
                    Kind="Both"
                    Name="ConfigJson" />
</ItemGroup>
```

The package uses an MSBuild task so binary files are read byte-for-byte during the build. The generated type is always `static partial`. Text files generate a `const string` member. Binary files generate a `ReadOnlySpan<byte>` member. Files marked as `Both` generate both members.

```csharp
namespace MyApp.Generated;

internal static partial class EmbeddedFiles
{
    public const string ConfigJsonText = "...";
    public static ReadOnlySpan<byte> ConfigJsonBytes => "..."u8;
    public const string HelloText = "...";
    public static ReadOnlySpan<byte> LogoBytes => new byte[] { ... };
}
```

## MSBuild Properties

| Property | Default | Description |
| -- | -- | -- |
| `EmbeddedConstantsNamespace` | `$(RootNamespace)`, then `$(MSBuildProjectName)` | Namespace of the generated class |
| `EmbeddedConstantsClassName` | `EmbeddedConstants` | Name of the generated class |
| `EmbeddedConstantsClassVisibility` | `internal` | Generated class visibility: `internal` or `public` |
| `EmbeddedConstantsMemberVisibility` | `public` | Generated member visibility: `internal` or `public` |
| `EmbeddedConstantsOutputPath` | `$(IntermediateOutputPath)\Meziantou.Framework.EmbeddedConstantsGenerator\EmbeddedConstants.g.cs` | Generated C# file path |
| `EmbeddedConstantsEmbedInBinlog` | `true` | Adds the generated file, which has the content of the embedded files, to the binary logs of MSBuild |
| `EmbeddedConstantsSupportReadOnlySpan` | Detected | `true` when the project can use `ReadOnlySpan<byte>`, for a project that has its own `System.ReadOnlySpan<T>` |

When the project is multi-targeted, the target framework is inserted into `EmbeddedConstantsOutputPath` unless the path already contains it, so each inner build writes to its own file. `Generated/EmbeddedConstants.g.cs` becomes `Generated/net10.0/EmbeddedConstants.g.cs`. The default path already varies by target framework and is left alone.

The prefixed forms `Meziantou_EmbeddedConstantsNamespace`, `Meziantou_EmbeddedConstantsClassName`, `Meziantou_EmbeddedConstantsClassVisibility`, `Meziantou_EmbeddedConstantsMemberVisibility`, `Meziantou_EmbeddedConstantsOutputPath`, `Meziantou_EmbeddedConstantsEmbedInBinlog`, and `Meziantou_EmbeddedConstantsSupportReadOnlySpan` are also supported and take precedence over the shorter aliases.

## EmbeddedConstant Metadata

| Metadata | Required | Description |
| -- | :--: | -- |
| `Kind` | ✔️ | `Text`, `Binary`, or `Both` |
| `Name` |  | Base name used for generated members |

The forms `EmbeddedConstantKind`, `Meziantou_EmbeddedConstantKind`, `EmbeddedConstantName`, and `Meziantou_EmbeddedConstantName` are also supported for compatibility.

## Naming

When `Name` is set, the value is converted to a valid PascalCase identifier and used as the member base name. Otherwise, the file name without extension is used. Invalid identifier characters are treated as word separators, and names that start with a digit are prefixed with `_`.

Text files append `Text` to the base name. Binary files append `Bytes`. Files marked as `Both` append both `Text` and `Bytes`.

Examples:

| File | Kind | Members |
| -- | -- | -- |
| `hello-world.txt` | `Text` | `HelloWorldText` |
| `appsettings.Development.json` | `Both` | `AppsettingsDevelopmentText`, `AppsettingsDevelopmentBytes` |
| `logo.bin` | `Binary` | `LogoBytes` |

If two implicit names collide, the generator tries a name based on the file path relative to the project directory. Files outside the project directory keep their original name, because a name derived from an absolute path would change with the location of the checkout. Remaining collisions are reported as MSBuild errors, and the files involved need explicit `Name` metadata.

A generated member may not have the same name as the generated class, since C# does not allow it. That is reported too.

## Text Encoding

Text files must be valid UTF-8. An optional UTF-8 BOM is stripped from the generated `const string`.

Byte members always mirror the file exactly, for every `Kind`. A file marked as `Both` whose content starts with a BOM therefore produces a `Text` member without the BOM and a `Bytes` member with it.

Text files larger than 1 MiB are rejected to avoid producing impractically large generated source. Binary files have no limit, but their content is part of the source the compiler reads: use an embedded resource for the files of more than a few hundred kilobytes.

## Requirements

- `dotnet build`, or `MSBuild.exe` and Visual Studio starting with MSBuild 17 (Visual Studio 2022).
- C# 7.3 or later.
- Binary constants need `ReadOnlySpan<byte>`: on .NET Framework and .NET Standard 2.0, reference the `System.Memory` package.

## Incremental Builds

The embedded files are read again only when one of them (length or last write time), the items, their metadata or an option changes.

## MSBuild Errors

| Id | Description |
| -- | -- |
| `MFECG0001` | Embedded constants namespace is invalid |
| `MFECG0002` | Embedded constants class name is invalid |
| `MFECG0003` | Embedded constant kind is missing |
| `MFECG0004` | Embedded constant kind is invalid |
| `MFECG0005` | Embedded constant member name is duplicated |
| `MFECG0006` | Embedded constant file cannot be read |
| `MFECG0007` | Embedded constant text file is not valid UTF-8 |
| `MFECG0008` | Embedded constant text file is too large |
| `MFECG0009` | Embedded constants visibility is invalid |
| `MFECG0010` | Embedded constant member name is the same as the generated class name |
| `MFECG0011` | The embedded constants could not be computed or written |
| `MFECG0012` | The target framework does not have `ReadOnlySpan<byte>`, which the bytes of a file need |
