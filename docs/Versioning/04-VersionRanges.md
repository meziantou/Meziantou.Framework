---
title: Version ranges
description: Parse NuGet and npm version ranges, create ranges, and check whether a version satisfies them.
---

A [SemanticVersionRange](cref:Meziantou.Framework.Versioning.SemanticVersionRange) is an interval of versions: an optional minimum and an optional maximum, each inclusive or exclusive. `Satisfies(version)` tells whether a version is in the range.

## NuGet ranges

[ParseNuGet](cref:Meziantou.Framework.Versioning.SemanticVersionRange.ParseNuGet) and [TryParseNuGet](cref:Meziantou.Framework.Versioning.SemanticVersionRange.TryParseNuGet) read the range syntax of NuGet package references:

<!-- ref:../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionRangeTests.cs;region=SemanticVersionRange_NuGet;format=md-fenced-code-block;dedent=true -->
```csharp
var range = SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)");
Assert.True(range.Satisfies(SemanticVersion.Parse("1.0.0")));
Assert.True(range.Satisfies(SemanticVersion.Parse("1.9.3")));
Assert.False(range.Satisfies(SemanticVersion.Parse("2.0.0")));

// A version alone is a minimum version
Assert.Equal("[1.0.0, )", SemanticVersionRange.ParseNuGet("1.0.0").ToString());

Assert.Equal("[1.0.0]", SemanticVersionRange.ParseNuGet("[1.0.0]").ToString());
Assert.Equal("(, 2.0.0]", SemanticVersionRange.ParseNuGet("(,2.0.0]").ToString());
Assert.False(SemanticVersionRange.TryParseNuGet("[1.0.0, 2.0.0", out _));

// The missing numbers of a version are zeros
Assert.Equal(range, SemanticVersionRange.ParseNuGet("[1.0, 2.0)"));
Assert.Equal("[1.0.0, )", SemanticVersionRange.ParseNuGet("1").ToString());

// The range without bounds is written as "*", which can be parsed back
Assert.Equal("*", SemanticVersionRange.ParseNuGet("(,)").ToString());
Assert.Equal(SemanticVersionRange.All, SemanticVersionRange.ParseNuGet("*"));
```
<!-- endref -->

| Range | Meaning |
| --- | --- |
| `1.0.0` | 1.0.0 or greater |
| `[1.0.0]` | 1.0.0 only |
| `[1.0.0,)` | 1.0.0 or greater |
| `(1.0.0,)` | Greater than 1.0.0 |
| `(,1.0.0]` | 1.0.0 or lower |
| `(,1.0.0)` | Lower than 1.0.0 |
| `[1.0.0,2.0.0]` | From 1.0.0 to 2.0.0, both included |
| `[1.0.0,2.0.0)` | From 1.0.0, included, to 2.0.0, excluded |
| `(1.0.0,2.0.0)` | Between 1.0.0 and 2.0.0, both excluded |
| `(,)`, `*` | Any version |

`[` and `]` include the bound, `(` and `)` exclude it. Spaces around the bounds are allowed. `*` is accepted because `ToString` writes the range without bounds this way; the other floating versions, such as `1.*`, are not supported.

The missing numbers of a version are zeros, as in NuGet: `1.0` and `1` mean 1.0.0 or greater, and `[1.0,2.0)` is the same as `[1.0.0,2.0.0)`. An [npm range](#npm-ranges) reads `1.0` differently, as any 1.0.x version. A version with four numbers, such as `1.0.0.0`, is not a [semantic version](02-GettingStarted.md), and is not supported.

## npm ranges

[ParseNpm](cref:Meziantou.Framework.Versioning.SemanticVersionRange.ParseNpm) and [TryParseNpm](cref:Meziantou.Framework.Versioning.SemanticVersionRange.TryParseNpm) read the range syntax of npm `package.json` files:

<!-- ref:../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionRangeTests.cs;region=SemanticVersionRange_Npm;format=md-fenced-code-block;dedent=true -->
```csharp
var caret = SemanticVersionRange.ParseNpm("^1.2.3");
Assert.Equal("[1.2.3, 2.0.0)", caret.ToString());
Assert.True(caret.Satisfies(SemanticVersion.Parse("1.9.0")));
Assert.False(caret.Satisfies(SemanticVersion.Parse("2.0.0")));

Assert.Equal("[0.2.3, 0.3.0)", SemanticVersionRange.ParseNpm("^0.2.3").ToString());
Assert.Equal("[1.2.3, 1.3.0)", SemanticVersionRange.ParseNpm("~1.2.3").ToString());
Assert.Equal("[1.2.3, 1.3.0)", SemanticVersionRange.ParseNpm("~>1.2.3").ToString());
Assert.Equal("[1.2.0, 1.3.0)", SemanticVersionRange.ParseNpm("1.2.x").ToString());
Assert.Equal("[1.2.0, 1.3.0)", SemanticVersionRange.ParseNpm("1.2").ToString());
Assert.Equal("[1.3.0, )", SemanticVersionRange.ParseNpm("> 1.2").ToString());
Assert.Equal("[1.0.0, 2.0.0]", SemanticVersionRange.ParseNpm("1.0.0 - 2.0.0").ToString());
Assert.Equal("[1.0.0, 2.0.0)", SemanticVersionRange.ParseNpm(">=1.0.0 <2.0.0").ToString());
Assert.Equal("[1.0.0]", SemanticVersionRange.ParseNpm("1.0.0").ToString());
Assert.Equal("*", SemanticVersionRange.ParseNpm("*").ToString());

// A range is a single interval, so a union of ranges is rejected
Assert.False(SemanticVersionRange.TryParseNpm("^1.0.0 || ^2.0.0", out _));
```
<!-- endref -->

| Range | Meaning |
| --- | --- |
| `1.0.0`, `=1.0.0` | 1.0.0 only |
| `>1.0.0`, `>=1.0.0`, `<1.0.0`, `<=1.0.0` | Comparisons |
| `>=1.0.0 <2.0.0` | Several comparisons separated by whitespace: all of them apply |
| `~1.2.3`, `~1.2`, `~1` | Patch changes: `>=1.2.3 <1.3.0`, `>=1.2.0 <1.3.0`, `>=1.0.0 <2.0.0` |
| `~>1.2.3`, `~>1.2`, `~>1` | Same as `~1.2.3`, `~1.2`, `~1` |
| `^1.2.3`, `^0.2.3`, `^0.0.3` | Changes that keep the left-most non-zero number: `>=1.2.3 <2.0.0`, `>=0.2.3 <0.3.0`, `>=0.0.3 <0.0.4` |
| `1.0.0 - 2.0.0` | Hyphen range: `>=1.0.0 <=2.0.0` |
| `1.0.0 - *`, `* - 2.0.0` | Hyphen range with a wildcard endpoint: `>=1.0.0`, `<=2.0.0` |
| `*`, `~*`, `^*`, empty string | Any version |
| `1.x`, `1` | Any 1.x.x version: `>=1.0.0 <2.0.0` |
| `1.2.x`, `1.2` | Any 1.2.x version: `>=1.2.0 <1.3.0` |
| `>1.2`, `>=1.2`, `<1.2`, `<=1.2` | Comparisons with a partial version: `>=1.3.0`, `>=1.2.0`, `<1.2.0`, `<1.3.0` |
| `>*`, `<*` | No version |

Whitespace is allowed between an operator and its version: `>= 1.0.0`. A component cannot have a leading zero, and a range is rejected when one of its bounds would have a component greater than `int.MaxValue`.

A [SemanticVersionRange](cref:Meziantou.Framework.Versioning.SemanticVersionRange) is a single interval, so a union such as `^1.0.0 || ^2.0.0` cannot be represented: [TryParseNpm](cref:Meziantou.Framework.Versioning.SemanticVersionRange.TryParseNpm) returns `false`, and the `FormatException` of [ParseNpm](cref:Meziantou.Framework.Versioning.SemanticVersionRange.ParseNpm) says so.

## Prerelease versions

[Satisfies](cref:Meziantou.Framework.Versioning.SemanticVersionRange.Satisfies) compares the version with the bounds using the [Semantic Versioning precedence](03-ComparingVersions.md), and nothing else. A prerelease version is in a range when it is between the bounds:

<!-- ref:../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionRangeTests.cs;region=SemanticVersionRange_Prerelease;format=md-fenced-code-block;dedent=true -->
```csharp
// Bounds are compared with the Semantic Versioning precedence, so a prerelease
// of the upper bound is lower than the upper bound
var range = SemanticVersionRange.ParseNpm("^1.2.3");
Assert.True(range.Satisfies(SemanticVersion.Parse("1.5.0-beta")));
Assert.True(range.Satisfies(SemanticVersion.Parse("2.0.0-beta")));
```
<!-- endref -->

npm and NuGet apply extra rules to prerelease versions when they resolve a dependency; [Satisfies](cref:Meziantou.Framework.Versioning.SemanticVersionRange.Satisfies) does not. To keep only stable versions, check [IsPrerelease](cref:Meziantou.Framework.Versioning.SemanticVersion.IsPrerelease) before you call it.

## Create a range

The constructor and the factory methods create a range from versions:

<!-- ref:../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionRangeTests.cs;region=SemanticVersionRange_Create;format=md-fenced-code-block;dedent=true -->
```csharp
var v1 = SemanticVersion.Parse("1.0.0");
var v2 = SemanticVersion.Parse("2.0.0");

var range = new SemanticVersionRange(v1, v2, isMinInclusive: true, isMaxInclusive: false);
Assert.Equal(SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)"), range);

Assert.Equal("(1.0.0, )", SemanticVersionRange.GreaterThan(v1).ToString());
Assert.Equal("(, 2.0.0)", SemanticVersionRange.LessThan(v2).ToString());
Assert.True(SemanticVersionRange.All.Satisfies(SemanticVersion.Parse("0.0.1-alpha")));
```
<!-- endref -->

- [Exact](cref:Meziantou.Framework.Versioning.SemanticVersionRange.Exact), [GreaterThan](cref:Meziantou.Framework.Versioning.SemanticVersionRange.GreaterThan), [GreaterThanOrEqual](cref:Meziantou.Framework.Versioning.SemanticVersionRange.GreaterThanOrEqual), [LessThan](cref:Meziantou.Framework.Versioning.SemanticVersionRange.LessThan) and [LessThanOrEqual](cref:Meziantou.Framework.Versioning.SemanticVersionRange.LessThanOrEqual) create a range with one or two bounds.
- [SemanticVersionRange.All](cref:Meziantou.Framework.Versioning.SemanticVersionRange.All) contains every version.
- [MinVersion](cref:Meziantou.Framework.Versioning.SemanticVersionRange.MinVersion), [MaxVersion](cref:Meziantou.Framework.Versioning.SemanticVersionRange.MaxVersion), [IsMinInclusive](cref:Meziantou.Framework.Versioning.SemanticVersionRange.IsMinInclusive) and [IsMaxInclusive](cref:Meziantou.Framework.Versioning.SemanticVersionRange.IsMaxInclusive) return the bounds. A bound is `null` when the range has no limit on that side.
- `ToString` writes the range in the NuGet format, and `*` for [All](cref:Meziantou.Framework.Versioning.SemanticVersionRange.All). [ParseNuGet](cref:Meziantou.Framework.Versioning.SemanticVersionRange.ParseNuGet) reads back the string of any range whose bounds are valid in the NuGet format. Two ranges are equal when their bounds are equal.
