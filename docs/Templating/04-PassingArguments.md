---
title: Passing arguments
description: Declare the arguments of a template and pass them by position or by name, including values of your own types.
---

A template receives values through arguments. Each argument is a parameter of the generated C# method: declare it with its name and its type, then pass the values when you run the template.

The name of an argument must be a C# identifier: another name throws an `ArgumentException`. A C# keyword is accepted, and the template writes it with an `@`: the argument `class` is `@class` in the code. Two arguments cannot have the same name.

> [!WARNING]
> The other settings of a template are pasted as code: the types of the arguments, the usings, the base class and the interfaces must be as trusted as the template itself.

## Pass values by position

`Run(params object?[])` passes the values in the order of [Arguments](cref:Meziantou.Framework.Templating.Template.Arguments):

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_Parameters;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template();
template.Load("Hello <%=Name%>!");
template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
var result = template.Run("Meziantou");
Assert.Equal("Hello Meziantou!", result);
```
<!-- endref -->

The number and the types of the values must match the arguments: otherwise, the call throws the exception of the .NET reflection API (`TargetParameterCountException`, `ArgumentException`).

## Pass values by name

The overloads of [Run](cref:Meziantou.Framework.Templating.Template.Run) that take an `IReadOnlyDictionary<string, object?>` or an `IDictionary<string, object?>` match the values to the arguments by name, with the comparer of the dictionary. The keys that match no argument are ignored:

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_NamedParameters;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template();
template.Load("Hello <%=Name%>!");
var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
{
    { "Name", "Meziantou" },
};
foreach (var argument in arguments)
{
    template.Arguments.Add(new TemplateArgument(argument.Key, argument.Value?.GetType()));
}

var result = template.Run(arguments);
Assert.Equal("Hello Meziantou!", result);
```
<!-- endref -->

An argument that has no value in the dictionary gets the default value of its type (`null`, `0`, `false`, …). Set [ThrowOnMissingArgument](cref:Meziantou.Framework.Templating.Template.ThrowOnMissingArgument) to get a [TemplateException](cref:Meziantou.Framework.Templating.TemplateException) that names the argument instead, so that a typo in a key does not silently produce a wrong document:

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_ThrowOnMissingArgument;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template { ThrowOnMissingArgument = true };
template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
template.Load("Hello <%=Name%>!");

var exception = Assert.Throws<TemplateException>(() => template.Run(new Dictionary<string, object?>(StringComparer.Ordinal)));
Assert.Equal("No value was provided for the argument 'Name'.", exception.Message);
```
<!-- endref -->

- A `null` value in the dictionary is a value: it does not throw.
- The key of an argument whose name is a keyword is the name with or without the `@`.
- To pass such a dictionary as the value of an argument by position, put it in an array: `template.Run([dictionary])`.
- An `ExpandoObject` is a model more often than a dictionary: `template.Run(model)` passes it by position, as the value of the first argument. To match its members to the arguments, convert it: `template.Run((IDictionary<string, object?>)model)`.
- When a value of the call is `dynamic`, C# chooses the overload at run time, and only a `Dictionary<string, object?>` is accepted as is. Convert the other dictionaries to `IReadOnlyDictionary<string, object?>` or `IDictionary<string, object?>` in a variable of that type, and avoid `dynamic` for the call.

## Pass values of your own types

The template is compiled on its own, so it only knows the types of the assemblies it references. To pass a value of a type of your application, reference the assembly that declares the type:

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_InvoiceType;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed record Invoice(string Customer, int ItemCount);
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_ModelArgument;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template();
template.AssemblyReferences.Add(typeof(Invoice));
template.Arguments.Add(new TemplateArgument("Invoice", typeof(Invoice)));
template.Load("Invoice for <%= Invoice.Customer %>: <%= Invoice.ItemCount %> items");

var result = template.Run(new Invoice("Contoso", 3));
Assert.Equal("Invoice for Contoso: 3 items", result);
```
<!-- endref -->

The type must be public, because the generated method is public. It can be nested in other public types, and generic:

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_GenericArgument;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template();
template.Arguments.Add(new TemplateArgument("Prices", typeof(Dictionary<string, List<int>>)));
template.Load("<%= Prices[\"Apples\"].Count %>");

var result = template.Run(new Dictionary<string, List<int>> { ["Apples"] = [1, 2] });
Assert.Equal("2", result);
```
<!-- endref -->

- Every generic argument must be public too, and specified: `typeof(List<>)` throws a `TemplateException`.
- Reference the assemblies that declare the generic arguments, as for any other type.

`string`, the numeric types, `DateTime`, arrays of them and the other types of the core library need no reference.

## Arguments without a type

An argument declared without a type is `dynamic`: the template accepts any value, and resolves its members when it runs:

<!-- ref:../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs;region=Template_DynamicParameters;format=md-fenced-code-block;dedent=true -->
```csharp
using var template = new Template();
template.Load("Value: <%=Value%>");
template.Arguments.Add(new TemplateArgument("Value", type: null)); // No type specified = dynamic
var result = template.Run(42);
Assert.Equal("Value: 42", result);
```
<!-- endref -->

Prefer typed arguments. With `dynamic`, a mistake in a member name is reported when the template runs instead of when it is compiled, each call is slower, and the compiled template can never be unloaded. See [Compilation and memory](08-CompilationAndMemory.md).
