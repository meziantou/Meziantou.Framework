# Meziantou.Framework.FastEnumGenerator

The source generator generates specialized enum helpers for selected enum types. `FastEnumAttribute` is in the `Meziantou.Framework.Annotations` namespace.

<!-- ref:../../samples/Meziantou.Framework.FastEnumGenerator.Samples/Color.cs;region=FastEnumGenerator_Declaration;format=md-fenced-code-block;dedent=true -->
```csharp
[assembly: FastEnumAttribute(typeof(Sample.Color), IsPublic = true, ExtensionMethodNamespace = "Sample.Extensions")]

namespace Sample;

public enum Color
{
    Blue,
    Red,
    Green,
}
```
<!-- endref -->

The generated class is emitted in the enum's namespace, or in `ExtensionMethodNamespace` when that is set.
Call sites must have that namespace in scope:

<!-- ref:../../samples/Meziantou.Framework.FastEnumGenerator.Samples/Program.cs;region=FastEnumGenerator_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
using Sample.Extensions; // only needed when ExtensionMethodNamespace is used

var name = Color.Blue.ToStringFast();
```
<!-- endref -->

## Generated methods

For each configured enum, the generator emits these instance extension methods:

- `string ToStringFast(this TEnum value)`
- `string ToStringFast(this TEnum value, bool useMetadata)`
- `bool HasFlagFast(this TEnum instance, TEnum flag)`
- `string? GetName(this TEnum instance)`

Method behavior:

- `ToStringFast` returns the declared enum name without using reflection. Values that are not a declared
  member are formatted the way `Enum.ToString` formats them: `[Flags]` enums are decomposed into their
  members, and anything else is formatted as its underlying number. When several members have the same
  value, the name is the one that .NET chooses.
- `ToStringFast(..., useMetadata: true)` uses metadata names when available.
- `GetName` matches `Enum.GetName`: it returns `null` when the value is not a declared member. Use
  `ToStringFast` if you want the numeric fallback instead.
- `HasFlagFast` uses typed bitwise operations (`(instance & flag) == flag`).

> `HasFlagFast` and `IsDefinedFast` are deliberately not called `HasFlag` and `IsDefined`. Members
> inherited from `System.Enum` win overload resolution over extension members, so methods with those
> names would never be called.

When the target project supports C# 14 extension members, the generator also emits static members on `extension(TEnum)`:

- `TEnum Parse(string value, bool ignoreCase)`
- `TEnum Parse(ReadOnlySpan<char> value, bool ignoreCase)`
- `TEnum Parse(string value, bool ignoreCase, bool useMetadata)`
- `TEnum Parse(ReadOnlySpan<char> value, bool ignoreCase, bool useMetadata)`
- `bool TryParse(string? value, bool ignoreCase, out TEnum result)`
- `bool TryParse(ReadOnlySpan<char> value, bool ignoreCase, out TEnum result)`
- `bool TryParse(string? value, bool ignoreCase, bool useMetadata, out TEnum result)`
- `bool TryParse(ReadOnlySpan<char> value, bool ignoreCase, bool useMetadata, out TEnum result)`
- `bool IsDefinedFast(TEnum value)`
- `ReadOnlySpan<string> GetNames(bool useMetadata)`
- `ReadOnlySpan<TEnum> GetValues()`

`Parse` and `TryParse` require .NET 6 or later, which has the generic span-based `Enum.TryParse` overloads.
`GetNames` and `GetValues` require `ReadOnlySpan<T>` (.NET Core 2.1 / .NET Standard 2.1 and later, or the
`System.Memory` package). They are not generated for the other target frameworks. On a project using
C# 13 or earlier, only the instance extension methods above are generated; they compile with C# 7.3 and later.

> `TEnum.TryParse(value, ignoreCase, out TEnum result)` is the method inherited from `System.Enum` when the type
> of the `out` argument is known. Use `out var` or `out _`, or set `useMetadata`, to call the generated method.

`GetNames` and `GetValues` order their results by the underlying value, like `Enum.GetNames` and
`Enum.GetValues`, so they can be substituted for those methods. Unlike them, they return a
`ReadOnlySpan<T>` rather than an array.

## Interceptors (opt-in)

Instead of rewriting your call sites, the generator can intercept the `System.Enum` calls in place, so
existing code gets the generated implementation with no source change. This is off by default because it
changes what a call does without changing what it looks like:

````xml
<PropertyGroup>
  <MeziantouFastEnumInterceptors>true</MeziantouFastEnumInterceptors>
</PropertyGroup>
````

It requires C# 12 or later (nothing is generated below that). The package's `.targets` adds the generated
namespace to `InterceptorsNamespaces` for you.

These calls are intercepted, for enums marked with `FastEnumAttribute`:

| Call | Replaced by |
| -- | -- |
| `value.ToString()` | `ToStringFast(value)` |
| `Enum.IsDefined<TEnum>(value)` | the generated `IsDefinedFast` |
| `Enum.GetName<TEnum>(value)` | the generated `GetName` |
| `Enum.GetNames<TEnum>()` | the generated names table |
| `Enum.GetValues<TEnum>()` | the generated values table |
| `Enum.Parse<TEnum>(value)`, `Enum.Parse<TEnum>(value, ignoreCase)` | the generated parser |
| `Enum.TryParse<TEnum>(value, out result)`, `Enum.TryParse<TEnum>(value, ignoreCase, out result)` | the generated parser |

Behavior is unchanged: `GetNames`/`GetValues` still return a fresh array the caller owns and still order
by the underlying value, `GetName` still returns `null` for an undefined value, and `Parse` still throws
the same exception, with the same message, for an invalid value.

Notes and limitations:

- Only the generic `Enum.X<TEnum>(...)` overloads are intercepted. The `Type`-based overloads return
  `object`/`Array`, which an interceptor cannot change.
- `Parse` and `TryParse`, with a `string` or a `ReadOnlySpan<char>`, are intercepted only on target
  frameworks with the span-based `Enum.TryParse` overloads (.NET 6 and later).
- `HasFlag()` is not intercepted: the JIT already replaces it by a bit test, and an interceptor would box
  both operands.
- The calls in expression trees are not intercepted: LINQ providers, such as Entity Framework Core, only
  translate the `System.Enum` methods.
- `ToString()` is declared on `System.Enum`, so its interceptor must take a
  `System.Enum` receiver and the value is boxed at the call site, exactly as it is today when calling
  `Enum.ToString()`. The win is skipping the reflection inside, not avoiding the box.
- Enabling this makes the generator inspect every `ToString`/`IsDefined`/`GetName`/`GetNames`/
  `GetValues`/`Parse`/`TryParse` invocation in the project to find call sites, which costs more at design time than the
  default mode.

## Analyzer rules

The package also ships analyzers and code fixes for enums configured with `FastEnumAttribute`.

The rules suggesting `Parse`, `TryParse`, `GetNames`, `GetValues` and `IsDefinedFast` are only reported
when the project supports C# 14 extension members and the target framework has the APIs they need, because
those members are not generated otherwise. The calls in expression trees are not reported.

<!-- analyzer-rules -->
| Id | Category | Description | Severity | Enabled |
| -- | -- | -- | :--: | :--: |
| `MFEG0001` | FastEnumGenerator | FastEnum target type is invalid | Error | ✔️ |
| `MFEG0002` | FastEnumGenerator | Use FastEnum Parse | Warning | ✔️ |
| `MFEG0003` | FastEnumGenerator | Use FastEnum TryParse | Warning | ✔️ |
| `MFEG0004` | FastEnumGenerator | Use FastEnum GetNames | Warning | ✔️ |
| `MFEG0005` | FastEnumGenerator | Use FastEnum GetValues | Warning | ✔️ |
| `MFEG0006` | FastEnumGenerator | Use FastEnum GetName | Warning | ✔️ |
| `MFEG0007` | FastEnumGenerator | Use FastEnum IsDefinedFast | Warning | ✔️ |
| `MFEG0008` | FastEnumGenerator | Use FastEnum ToStringFast | Warning | ✔️ |
| `MFEG0009` | FastEnumGenerator | FastEnum target enum has no members | Warning | ✔️ |
| `MFEG0010` | FastEnumGenerator | FastEnum extension method namespace is invalid | Error | ✔️ |
<!-- analyzer-rules -->

### Metadata names

`useMetadata` uses names from:

- `DisplayAttribute.Name`
- `DisplayNameAttribute.DisplayName`
- `EnumMemberAttribute.Value`

When metadata is not available for a member, the declared enum name is used.

# Additional resources

- [Caching Enum.ToString to improve performance](https://www.meziantou.net/caching-enum-tostring-to-improve-performance.htm)
