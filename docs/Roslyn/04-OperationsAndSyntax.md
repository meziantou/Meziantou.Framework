---
title: Operations and syntax
description: Unwrap conversions, follow the value of locals and fields, walk operations, and parenthesize generated expressions.
---

## Follow values

`TryGetConstantValue` returns the constant value of an operation, and `GetActualType` the type of the value it holds, which can be more precise than its declared type. Both unwrap the implicit conversions that keep the value, such as boxing, and, by default, follow the value of locals, fields and properties to the value assigned to them:

<!-- ref:../../tests/Meziantou.Framework.Roslyn.Tests/RoslynHelperTests.cs;region=Roslyn_TryGetConstantValue;format=md-fenced-code-block;dedent=true -->
```csharp
var syntaxTree = CSharpSyntaxTree.ParseText("""
    public class Sample
    {
        private readonly object _field = 3;

        public void M()
        {
            var value = 41;
            value = 42;
            object fromLocal = value;
            object fromField = _field;
            double converted = value;
        }
    }
    """);
var compilation = CSharpCompilation.Create("Sample", [syntaxTree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
var semanticModel = compilation.GetSemanticModel(syntaxTree);
var initializers = syntaxTree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>()
    .ToDictionary(declarator => declarator.Identifier.ValueText, declarator => semanticModel.GetOperation(declarator.Initializer!.Value)!, StringComparer.Ordinal);

// "value" is a local whose last assignment before the read is 42
Assert.True(initializers["fromLocal"].TryGetConstantValue(out var localValue, CancellationToken.None));
Assert.Equal(42, localValue);
Assert.Equal(SpecialType.System_Int32, initializers["fromLocal"].GetActualType(CancellationToken.None)?.SpecialType);

// "_field" is a readonly field initialized to 3
Assert.True(initializers["fromField"].TryGetConstantValue(out var fieldValue, CancellationToken.None));
Assert.Equal(3, fieldValue);

// The conversion from int to double is applied to the value of the local
Assert.True(initializers["converted"].TryGetConstantValue(out var convertedValue, CancellationToken.None));
Assert.Equal(42d, convertedValue);
```
<!-- endref -->

The analysis stays local and conservative. It follows a local within the member that declares it, and the initializer of a `private readonly` field or a `private` get-only property, which no other code can change. When the value may come from several places, it stops: `TryGetConstantValue` returns `false`, and `GetActualType` returns the declared type. This is the case after a write that may not run, such as one in a branch or on the right of `&&`, for a variable that a loop changes, such as its counter, after a `goto`, a deconstruction, or a `ref` or `out` argument, and when a reference to the variable exists (`ref var alias = ref value;`). Pass `useDataFlowAnalysis: false` to only unwrap the conversions.

An implicit conversion that changes the value, such as `int` to `long` or a user-defined conversion, is not unwrapped: in `long value = 42;`, `value` is the `long` 42, not the `int` 42.

`TryGetConstantValue` applies the implicit numeric conversions to the values it follows, so the result has the type of the conversion: when `int value = 3;` is passed to a `double` parameter, the value of the argument is the `double` 3. The conversions are applied in order, as some lose precision: `16777217` converted to `float`, then to `double`, is `16777216`. For the other conversions of a value that is not a constant expression, it returns `false`: the explicit, enum, user-defined and nullable (`int` to `long?`) conversions that change the value, and the conversions from or to `nint` and `nuint`, whose size depends on the platform.

The initializer of an instance field or property of a struct is not followed, as `default(T)` does not run it. The one of a property with a `get` body, such as `private int Value { get => field + 1; } = 1;`, is not either.

Roslyn throws `InvalidOperationException` when it binds some invalid code, such as the attribute `[A($$ = 0)]`, which analyzers see while the code is being typed. The analysis then gives the answer of `useDataFlowAnalysis: false` instead of throwing.

## Operations

| Method | Description |
| --- | --- |
| `UnwrapImplicitConversions()` | The operand of all the implicit conversions around an operation, such as the boxing of `object o = 42`, including the ones that change the value. |
| `UnwrapConversions()` | The operand of all the conversions, explicit casts included. |
| `UnwrapLabels()` | The operation of a labeled statement. |
| `Ancestors()` | The parents of an operation, from the closest. |
| `IsInNameofOperation()` | The operation is inside a `nameof(...)`, where nothing is evaluated. |
| `GetContainingMethod()` | The closest function that contains the operation: a method, constructor, accessor, operator, local function or lambda, or the entry point for a top-level statement. It is `null` in the initializer of a field or a property. |
| `InParameterOrder()` | The arguments of an invocation or an object creation sorted by the ordinal of their parameter, as named arguments keep the source order. |

## Syntax

| Method | Description |
| --- | --- |
| `Parenthesize()` | Wraps an expression in parentheses, to use it as an operand or as the target of a member access in generated code. |
| `HasAutoGeneratedComment()` | The node starts with an `<auto-generated>` comment. |
| `GetLine()`, `GetEndLine()`, `GetLineSpan()`, `SpansMultipleLines()` | The lines of a node, a token or a trivia. |
| `Diagnostic.FindNode()` | The syntax node at the location of a diagnostic, for a suppressor or a code fix. |

When the project references a Roslyn workspaces package, `Parenthesize` annotates the parentheses with `Simplifier.Annotation`, so a code fix removes the ones the final document does not need. The trivia of the expression stays inside the parentheses.

## Characters of string literals

`token.ValueText` is the value of a string literal, but its indices are not positions in the source: an escape sequence such as `\t` or `\u0041` is several characters of the source for one character of the value, and the delimiters (`@"`, `"""`, `u8`...) come before or after it. To report a diagnostic on a character of a literal, convert the token with `CSharpVirtualCharService`: it returns each character of the value with the span of the source that produces it.

<!-- ref:../../tests/Meziantou.Framework.Roslyn.Tests/RoslynHelperTests.cs;region=Roslyn_CSharpVirtualCharService;format=md-fenced-code-block;dedent=true -->
```csharp
var syntaxTree = CSharpSyntaxTree.ParseText("""var text = "G\u006fo";""");
var token = syntaxTree.GetRoot().DescendantTokens().First(token => token.IsKind(SyntaxKind.StringLiteralToken));

var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);
Assert.False(chars.IsDefault); // default when the literal has errors
Assert.Equal("Goo", chars.CreateString());

// The second character of the value is written "\u006f" in the source
Assert.Equal('o', chars[1].Value);
Assert.Equal(@"\u006f", syntaxTree.GetText().ToString(chars[1].Span));

// The location of the character, to report a diagnostic on it
var location = Location.Create(syntaxTree, chars[1].Span);
Assert.Equal(13, location.GetLineSpan().StartLinePosition.Character);
```
<!-- endref -->

`TryConvertToVirtualChars` supports the regular, verbatim, raw and UTF-8 string literals, the character literals, and the text of the interpolated strings (`InterpolatedStringTextToken`). It returns the `default` sequence (`IsDefault` is `true`) when the token is not one of them, when it has errors, when it is in a preprocessor directive such as `#line`, or when the parser skipped it.

- Each character of the value is one `VirtualChar`: a character outside the Basic Multilingual Plane is two of them, one for each UTF-16 code unit. In an escape sequence such as `\U0001F600`, the high surrogate maps to `\U0001` and the low surrogate to `F600`.
- In the text of an interpolated string, `{{` and `}}` are one brace of the value, while `ValueText` keeps them doubled.
- The indentation of a multi-line raw string literal is not part of its value: the spans of its lines are not contiguous. `Find(position)` returns the character at a position of the source, or `null` for the indentation.
- `TryGetEscapeCharacter` returns the character to write after a backslash to escape a character in a regular string literal, such as `t` for a tab.

The code is based on the `CSharpVirtualCharService` of Roslyn, which is internal to the Roslyn workspaces.
