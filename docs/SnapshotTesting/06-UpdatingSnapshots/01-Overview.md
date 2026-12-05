---
title: Updating snapshots
description: Review and approve new snapshots with the approval tool, an update strategy or a merge tool, and keep CI strict.
---

When a snapshot does not match, the test fails, the new content is written to an `.actual` file next to the verified
file, and the failure message lists the files that changed, appeared or disappeared. Review the difference, then either
fix the code or approve the new snapshot. There are three ways to approve:

- **Approve the actual files** after the run, with the approval tool or by renaming the files yourself. Nothing changes
  until you decide. See [The approval tool](03-ApprovalTool.md).
- **Let the test run overwrite the verified files**, with the [Overwrite](cref:Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategy.Overwrite) or [OverwriteWithoutFailure](cref:Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure) update strategy,
  and review the result in your version control diff. See [Update strategies](02-UpdateStrategies.md).
- **Merge each change in a merge tool** that the test run opens, with the [MergeTool](cref:Meziantou.Framework.SnapshotTesting.MergeTool) or [MergeToolSync](cref:Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategy.MergeToolSync) strategy. See
  [Merge tools](04-MergeTools.md).

The default strategy, [Disallow](cref:Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategy.Disallow), never changes a verified file: you approve with the tool. Whatever the strategy,
snapshots are never updated on a build server, in a continuous testing runner or when the tests are run by an LLM agent.
See [Continuous integration](05-ContinuousIntegration.md).

- [Update strategies](02-UpdateStrategies.md): what happens when a snapshot does not match, and how to choose a strategy
  for a run.
- [The approval tool](03-ApprovalTool.md): approve every actual file, or one by one, from the command line.
- [Merge tools](04-MergeTools.md): which tool is started, and how to choose it.
- [Continuous integration](05-ContinuousIntegration.md): the environments where snapshots are never updated.

## The failure message

The failure message gives the full path of each verified file and of its actual file, grouped by what happened to the
snapshot, then the steps to resolve the failure:

```text
Snapshots do not match.

Changed snapshot files:
  * Verified: /src/MyTests/__snapshots__/MyTests_Render.verified.txt
    Actual:   /src/MyTests/__snapshots__/MyTests_Render.actual.txt

Resolution guidance:
  - Compare each Verified/Actual pair listed above, for example in a diff tool.
  - If the actual content is correct, approve it: rename each .actual file to its .verified file, replacing the existing one.
    To approve them from the command line, install (or update) the approval tool, then run it on the snapshot folder:
      dotnet tool update --global Meziantou.Framework.SnapshotTesting.Tool
      Meziantou.Framework.SnapshotTesting.Tool approve --folder "/src/MyTests/__snapshots__"
    The tool approves every .actual file of the folder, including those of other failed tests.
    You can also re-run the test with the environment variable SNAPSHOTTESTING_STRATEGY=Overwrite (or OverwriteWithoutFailure) to update the .verified files automatically.
  - If the verified content is correct, fix the code so that it produces the content of the .verified files again.
  - Re-run the test.
```

- **Changed snapshot files** have a verified file whose content differs. When a comparer explains the difference, such
  as an image similarity score below its threshold, the explanation follows the paths.
- **New snapshot files** have no verified file yet: the test runs for the first time, or the assertion produces more
  files than before.
- **Obsolete snapshot files** are verified files that the assertion no longer produces. Delete them.

The approval tool commands are only given when every snapshot is in a `__snapshots__` folder and uses the default
naming, as the tool only finds those files. With [Overwrite](cref:Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategy.Overwrite), the verified files are already updated when the test
fails, so the message asks you to review the changes instead.
