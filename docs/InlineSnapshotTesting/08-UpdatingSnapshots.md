---
title: Updating snapshots
description: Choose how inline snapshots are updated in your source code, for every test or for a single run.
---

When a snapshot does not match, the test fails and the failure message shows the difference between the expected and the actual value. A missing snapshot (`null`) is not shown as an empty line: a note at the end of the message says which value is `null`, so it cannot be confused with an empty string.

```text
Snapshots do not match:
- Snapshot
+ Received


  FirstName: Gérald
- LastName: Barre
+ LastName: Barré

Resolution guidance:
  - In the difference above, lines starting with '-' are only in the snapshot, and lines starting with '+' are only in the received value.
  - If the received value is correct, update the snapshot in the source code:
    - remove the lines starting with '-' from the snapshot
    - add the lines starting with '+' to the snapshot
  - To update the snapshot automatically, re-run the test with the environment variable INLINESNAPSHOTTESTING_STRATEGY=Overwrite (the test still fails), or OverwriteWithoutFailure (the test passes). Review the change in the source code (for example with 'git diff').
  - If the snapshot is correct, fix the code under test so that it produces the snapshot.
  - Re-run the test.
```

When the difference is longer than 30 lines, the long runs of unchanged lines are hidden. Each remaining section starts with an `@@` line that gives its first line and its number of lines, in the snapshot (`-`) and in the received value (`+`), and keeps 3 unchanged lines around each change:

```text
@@ -47,7 +47,7 @@
  Id: 12
  FirstName: Gérald
  Country: Canada
- LastName: Barre
+ LastName: Barré
  City: Montreal
  Language: fr
  IsActive: true
```

The changed lines are always shown in full. To format the difference another way, set [ErrorMessageFormatter](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.ErrorMessageFormatter).

When the snapshot cannot be updated in the source code, for instance because the file changed since the build, the message starts with the reason and what to do, followed by the difference.

[InlineSnapshotSettings.SnapshotUpdateStrategy](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.SnapshotUpdateStrategy) decides whether the library also updates the snapshot in your source code:

| Strategy | Source file | Test |
| --- | --- | --- |
| [SnapshotUpdateStrategy.Disallow](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Disallow) (default) | Never changed | Fails |
| [SnapshotUpdateStrategy.Overwrite](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Overwrite) | The snapshot is rewritten | Fails |
| [SnapshotUpdateStrategy.OverwriteWithoutFailure](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure) | The snapshot is rewritten | Passes |
| [SnapshotUpdateStrategy.MergeTool](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.MergeTool) | A merge tool opens on the change, and you accept it or not | Fails |
| [SnapshotUpdateStrategy.MergeToolSync](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.MergeToolSync) | A merge tool opens on the change; the test waits for it to close | Fails |

With [Disallow](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Disallow), copy the actual value from the failure message into the test, or run the tests again with another strategy. Whatever the strategy, snapshots are never updated on a build server, in a continuous testing runner or when the tests are run by an LLM agent (see [Continuous integration](10-ContinuousIntegration.md)).

## Choose a strategy for a run

Set the `INLINESNAPSHOTTESTING_STRATEGY` environment variable to the name of a strategy, ignoring case ([Overwrite](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Overwrite), `mergetool`, `OVERWRITEWITHOUTFAILURE`). It sets the default value of [SnapshotUpdateStrategy](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy); a strategy set in code takes precedence. A value that is not the name of a strategy is ignored, and the failure message says so.

```bash
INLINESNAPSHOTTESTING_STRATEGY=Overwrite dotnet test
```

## Choose a strategy in code

To change the strategy of every test, set it in a module initializer (see [Settings](03-Settings.md#configure-every-test)):

<!-- ref:../../samples/Meziantou.Framework.InlineSnapshotTesting.Samples/ReadmeSnippets.cs;region=InlineSnapshot_UseMergeTool;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshotSettings.Default = InlineSnapshotSettings.Default with
{
    SnapshotUpdateStrategy = SnapshotUpdateStrategy.MergeTool,
};
```
<!-- endref -->

To change it for one assertion:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_Disallow;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshot
    .WithSettings(settings => settings.SnapshotUpdateStrategy = SnapshotUpdateStrategy.Disallow)
    .Validate(new { Name = "meziantou" }, "Name: meziantou");
```
<!-- endref -->

## Which one to use

- **[Disallow](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Disallow)** never changes your source code during a test run: the right default for shared machines and automation, and for teams that prefer to edit snapshots by hand.
- **[MergeTool](cref:Meziantou.Framework.InlineSnapshotTesting.MergeTool)** and **[MergeToolSync](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.MergeToolSync)** suit an interactive session in an IDE: each change opens in your diff tool, and you decide. See [Merge tools](09-MergeTools.md).
- **[Overwrite](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Overwrite)** suits a change that updates many snapshots on purpose: run the tests once, review the diff of your source files in your version control tool, and run them again. The first run fails, so you cannot miss that snapshots changed.
- **[OverwriteWithoutFailure](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure)** writes new snapshots in a single run. Use it for a run you review afterwards, never as a permanent setting: it hides every regression.

## Rewrite every snapshot

[ForceUpdateSnapshots](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.ForceUpdateSnapshots) rewrites the snapshots even when they match, for instance to apply new [string formats](06-StringFormatsAndSourceFiles.md) or a new indentation to existing snapshots. Combine it with [OverwriteWithoutFailure](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure):

<!-- ref:../../samples/Meziantou.Framework.InlineSnapshotTesting.Samples/ReadmeSnippets.cs;region=InlineSnapshot_ForceUpdateSnapshots;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshotSettings.Default = InlineSnapshotSettings.Default with
{
    ForceUpdateSnapshots = true, // Override the snapshot even if the value matches the expected value
    SnapshotUpdateStrategy = SnapshotUpdateStrategy.OverwriteWithoutFailure,
};
```
<!-- endref -->

## Migrate from version 3

Since version 4, snapshot updates are disabled by default ([Disallow](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.Disallow)). Version 3 opened a merge tool. To keep the behavior of version 3, set the strategy to [MergeTool](cref:Meziantou.Framework.InlineSnapshotTesting.MergeTool), as shown above, or to [MergeToolSync](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotUpdateStrategy.MergeToolSync) to wait for the merge tool to close before the test continues.
