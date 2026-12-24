---
title: Helper methods
description: Write your own assertion methods that update the inline snapshot of their caller.
---

A helper method can call [InlineSnapshot.Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate) to share settings or preparation between tests. The snapshot to update is then an argument of the call to the helper, not of the call to [Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate). Tell the library where it is:

1. Decorate the helper with [\[InlineSnapshotAssertion\]](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotAssertionAttribute), and give it the name of the parameter that holds the snapshot.
2. Add `[CallerFilePath]` and `[CallerLineNumber]` parameters to the helper, and forward them to [Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate).

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_HelperMethod;format=md-fenced-code-block;dedent=true -->
```csharp
var instance = new { FirstName = "Gérald", LastName = "Barré" };
Helper(instance, """
    FirstName: String_0
    LastName: String_1
    """); // This string is updated when the snapshot changes

[InlineSnapshotAssertion(nameof(expected))] // name of the parameter that contains the snapshot
static void Helper(object data, string expected, [CallerFilePath] string? filePath = null, [CallerLineNumber] int lineNumber = -1)
{
    InlineSnapshot
        .WithSerializer(options => options.ScrubValue<string>())
        .Validate(data, expected, filePath, lineNumber);
}
```
<!-- endref -->

When the snapshot changes, the library updates the `expected` argument of the call to `Helper` in the test.

Without the forwarded caller information, the location points inside the helper instead of its caller: the update fails and asks you to add the parameters. The helper can be a local function, as above, or a regular method.

The helper can also be an extension method. The library reads the receiver of the call to tell the extension syntax (`value.Check("...")`) from a static call (`HelperExtensions.Check(value, "...")`), including a static call through a `using` alias declared in the same file. When the receiver could be either a value or a type, such as an alias declared in another file by a `global using`, and two arguments hold the old snapshot, the update fails rather than changing the input of the test: name the snapshot argument (`expected: "..."`) so it can be found.

## Helpers that run a callback

A helper can run code of its caller, such as a lambda, and this code can validate its own snapshots. The library compares the location of each call with the PDB to find the one that failed, so every snapshot is updated in its own call:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_HelperWithCallback;format=md-fenced-code-block;dedent=true -->
```csharp
ValidateSteps(new { Name = "outer" }, "Name: outer", () =>
{
    InlineSnapshot.Validate(new { Name = "inner" }, "Name: inner");
});

[InlineSnapshotAssertion(nameof(expected))]
static void ValidateSteps(object data, string expected, Action nestedStep, [CallerFilePath] string? filePath = null, [CallerLineNumber] int lineNumber = -1)
{
    nestedStep();
    InlineSnapshot.Validate(data, expected, filePath, lineNumber);
}
```
<!-- endref -->

A helper can also call [Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate) through other methods, decorated or not, as long as they all forward the caller information.
