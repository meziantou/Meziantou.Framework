---
title: Using FullPath members
description: The rules that replace Path, Directory and Environment methods with their FullPath equivalents, and the differences to know before you apply their fixes.
---

These rules report a call to a `Path`, `Directory` or `Environment` method that receives a [FullPath](cref:Meziantou.Framework.FullPath) or that has a [FullPath](cref:Meziantou.Framework.FullPath) equivalent. They are all Info rules, and all of them but `MFFP0023` have a code fix.

| Rule | Reported | Fixed to |
| --- | --- | --- |
| `MFFP0001` | `Path.GetFullPath(fullPath)` | `fullPath` |
| `MFFP0002` | `left / right`, where `right` is a [FullPath](cref:Meziantou.Framework.FullPath) | `right` |
| `MFFP0003` | `Path.GetFullPath(value, basePath)`, where `basePath` is a [FullPath](cref:Meziantou.Framework.FullPath) | `basePath / value` |
| `MFFP0004` | `Path.Combine(fullPath, "value1", "value2")` | `fullPath / "value1" / "value2"` |
| `MFFP0005` | `Path.GetFileName(fullPath)` | `fullPath.Name` |
| `MFFP0006` | `Path.GetFileNameWithoutExtension(fullPath)` | `fullPath.NameWithoutExtension` |
| `MFFP0007` | `Path.GetExtension(fullPath)` | `fullPath.Extension` |
| `MFFP0008` | `Path.GetDirectoryName(fullPath)` | `fullPath.Parent` |
| `MFFP0009` | `Path.ChangeExtension(fullPath, extension)` | `fullPath.WithExtension(extension)` |
| `MFFP0010` | `Path.GetRelativePath(root, fullPath)`, where both are [FullPath](cref:Meziantou.Framework.FullPath) | `fullPath.MakePathRelativeTo(root)` |
| `MFFP0019` | `FullPath.FromPath(fullPath)` | `fullPath` |
| `MFFP0019` | `FullPath.FromPath(Path.GetFullPath(path))` | `FullPath.FromPath(path)` |
| `MFFP0019` | `FullPath.FromPath(Path.Combine(path1, path2))` | `FullPath.Combine(path1, path2)` |
| `MFFP0020` | `FullPath.FromPath(info.FullName)` | `FullPath.FromFileSystemInfo(info)` |
| `MFFP0022` | `Directory.CreateDirectory(fullPath.Parent);` | `fullPath.CreateParentDirectory();` |
| `MFFP0023` | `Directory.GetParent(fullPath)` | No fix: use `fullPath.Parent` |
| `MFFP0024` | `Path.GetTempPath()` | [FullPath.GetTempPath()](cref:Meziantou.Framework.FullPath.GetTempPath) |
| `MFFP0024` | `Environment.GetFolderPath(folder)` | `FullPath.GetFolderPath(folder)` |

The rules read the arguments by parameter, so they also report the calls with named arguments, in any order: `Path.Combine(path2: "a", path1: fullPath)` becomes `fullPath / "a"`.

The sections below give the details of each rule: the cases it does not report, the cases where its fix is not offered, and the differences of behavior between the original code and the fixed code.

## When a fix is not offered

The diagnostic is always reported, but its fix is only offered when the fixed code compiles and gives the same result. In the other cases, change the code by hand.

- **The type of the expression matters.** The fixes of `MFFP0001`, `MFFP0003`, `MFFP0004`, `MFFP0008`, `MFFP0009` and `MFFP0024` replace a `string` with a [FullPath](cref:Meziantou.Framework.FullPath). They are offered where a `string` is required, such as an argument, a declared variable or a return value. They are not offered when the result is the receiver of a member (`Path.Combine(fullPath, "a").Length`), is compared with `null` or with another [FullPath](cref:Meziantou.Framework.FullPath), is the left operand of `??`, is tested with `is` or `switch`, is converted to `object`, or gives its type to a `var` variable, a tuple, an array, a lambda or a generic method.
- **The trailing separator matters.** A [FullPath](cref:Meziantou.Framework.FullPath) has no trailing separator, and the `+` operator normalizes its result: `fullPath / "dir" + "/"` is `fullPath / "dir"`. A check such as `path.StartsWith(Path.Combine(fullPath, "dir") + "/")` would then accept `dir-secret`. The fixes are not offered when the last segment ends with a separator, or when the result is followed by a string other than a constant without a separator, such as `".bak"`. Use [IsChildOf](cref:Meziantou.Framework.FullPath.IsChildOf) for such a check.
- **A dot or a space at the end of the last segment matters**, because Windows removes them. `Path.Combine(fullPath, "report.") + "pdf"` names `report.pdf`, and `fullPath / "report." + "pdf"` names `reportpdf`. The fixes are not offered when the last segment ends with a dot or a space, unless it is `.` or `..` and no text follows it.
- **A comment would be lost**, such as `Path.Combine(fullPath, /* the name */ "a")`. The comments around the call are kept.
- **Arguments with side effects would be dropped or reordered**, such as a method call in an ignored argument, or method calls in the two arguments of `Path.GetFullPath(path, basePath)`: the fixed code evaluates the base path first.
- **The call is a statement**: its result is not used, so there is nothing to replace.

The last segment is not always known when the code is compiled. When it is a variable whose value ends with a separator, `Path.Combine` keeps the separator and the `/` operator removes it.

## MFFP0001: Use FullPath directly instead of Path.GetFullPath

A [FullPath](cref:Meziantou.Framework.FullPath) is already a full path: `Path.GetFullPath(fullPath)` returns its string unchanged. The rule also reports the overload with a base path, whose base is then ignored.

- The fix keeps the argument as written: `Path.GetFullPath(fullPath.Value)` becomes `fullPath.Value`.
- It is not offered when the base path may have side effects, such as a method call.
- `Path.GetFullPath` throws on the empty path; the fixed code returns it.

## MFFP0002: Use the right FullPath operand directly

`left / right` returns `right` when `right` is a [FullPath](cref:Meziantou.Framework.FullPath): a full path is rooted, and the `/` operator, like `Path.Combine`, ignores the left operand when the right one is rooted. The fix keeps the right operand only.

The empty path is not rooted: `left / FullPath.Empty` is `left`. The fix is not offered for `FullPath.Empty` and `default(FullPath)`. When `right` is a variable that can hold the empty path, the fixed code returns the empty path instead of `left`.

## MFFP0003: Use '/' with a FullPath base instead of Path.GetFullPath

`Path.GetFullPath(value, basePath)` resolves `value` against a [FullPath](cref:Meziantou.Framework.FullPath) base: `basePath / value` does the same and returns a [FullPath](cref:Meziantou.Framework.FullPath). The fix is not offered when `value` is a [FullPath](cref:Meziantou.Framework.FullPath) too: `MFFP0001` reports that case.

The two expressions differ for a path that is relative to a drive on Windows, such as `D:folder` or `\folder`: `Path.GetFullPath` resolves it against the drive of the base path, and the `/` operator against the current directory. The fix is not offered when `value` is a constant with this syntax.

## MFFP0004: Use '/' operator instead of Path.Combine

The rule reports `Path.Combine` when any of its arguments is a [FullPath](cref:Meziantou.Framework.FullPath), including the overloads with five arguments or more. It does not report `Path.Join`, which concatenates its arguments even when one of them is rooted, unlike the `/` operator.

- The fix starts from the last [FullPath](cref:Meziantou.Framework.FullPath) argument and appends the following arguments with `/`. The arguments before it are dropped: `Path.Combine` ignores them, because a [FullPath](cref:Meziantou.Framework.FullPath) is rooted. `Path.Combine("value1", "value2", fullPath)` becomes `fullPath`.
- It is not offered when a dropped argument may have side effects, such as a method call.
- It is not offered when the last [FullPath](cref:Meziantou.Framework.FullPath) argument is `FullPath.Empty` or `default(FullPath)`: the empty path is not rooted, so `Path.Combine` does not ignore the arguments before it. When this argument is a variable that can hold the empty path, the dropped arguments change the result.
- The fixed expression is a [FullPath](cref:Meziantou.Framework.FullPath). Where a `string` is required, it converts implicitly.

## MFFP0005, MFFP0006, MFFP0007: name and extension

`Path.GetFileName`, `Path.GetFileNameWithoutExtension` and `Path.GetExtension` with a [FullPath](cref:Meziantou.Framework.FullPath) argument are replaced with the [Name](cref:Meziantou.Framework.FullPath.Name), [NameWithoutExtension](cref:Meziantou.Framework.FullPath.NameWithoutExtension) and [Extension](cref:Meziantou.Framework.FullPath.Extension) properties, which return the same strings. A complex argument is put in parentheses: `Path.GetFileName(condition ? a : b)` becomes `(condition ? a : b).Name`. See [Names, extensions and parents](../04-NamesAndExtensions.md).

## MFFP0008: Use FullPath.Parent instead of Path.GetDirectoryName

- `Path.GetDirectoryName` returns `null` for a root folder; [Parent](cref:Meziantou.Framework.FullPath.Parent) returns the empty path, which converts to an empty string. Code that checks the result for `null` must check [IsEmpty](cref:Meziantou.Framework.FullPath.IsEmpty) instead.
- The fix is not offered when the code checks the result for `null`, with `== null`, `is null`, `??` or `?.`.

## MFFP0009: Use FullPath.WithExtension instead of Path.ChangeExtension

`fullPath.WithExtension(extension)` changes the extension like `Path.ChangeExtension`, and returns a [FullPath](cref:Meziantou.Framework.FullPath). When the new name would be `.` or `..`, `Path.ChangeExtension` returns the path of a folder, while [WithExtension](cref:Meziantou.Framework.FullPath.WithExtension) returns the path unchanged.

## MFFP0010: Use FullPath.MakePathRelativeTo instead of Path.GetRelativePath

The rule only reports calls where both arguments are [FullPath](cref:Meziantou.Framework.FullPath) values. Note the order of the arguments: `Path.GetRelativePath(relativeTo, path)` becomes `path.MakePathRelativeTo(relativeTo)`. On an empty path, [MakePathRelativeTo](cref:Meziantou.Framework.FullPath.MakePathRelativeTo) throws an `InvalidOperationException` where `Path.GetRelativePath` throws an `ArgumentException`; on an empty folder, it returns the full path where `Path.GetRelativePath` throws.

## MFFP0019: Simplify the FullPath.FromPath call

The rule reports three calls whose [FromPath](cref:Meziantou.Framework.FullPath.FromPath) is redundant:

- `FullPath.FromPath(fullPath)` converts a [FullPath](cref:Meziantou.Framework.FullPath) to a string and back. The fix keeps the [FullPath](cref:Meziantou.Framework.FullPath).
- `FullPath.FromPath(Path.GetFullPath(path))`: [FromPath](cref:Meziantou.Framework.FullPath.FromPath) already resolves the path. On an empty string, `Path.GetFullPath` throws, while the fixed code returns the empty path.
- `FullPath.FromPath(Path.Combine(...))`: [FullPath.Combine](cref:Meziantou.Framework.FullPath.Combine) takes the same arguments. The fix is not offered when named arguments are not in the order of the parameters. `Path.Join` is not reported.

## MFFP0020: Use FullPath.FromFileSystemInfo instead of FullPath.FromPath

`FullPath.FromPath(info.FullName)`, where `info` is a `FileInfo`, a `DirectoryInfo` or another `FileSystemInfo`, becomes `FullPath.FromFileSystemInfo(info)`. When `info` is `null`, the original code throws a `NullReferenceException`, while the fixed code returns the empty path.

## MFFP0022: Use FullPath.CreateParentDirectory instead of Directory.CreateDirectory

The rule reports `Directory.CreateDirectory(fullPath.Parent)` when its result is not used. It does not report the call when the returned `DirectoryInfo` is used, or with the overload that takes a `UnixFileMode`: [CreateParentDirectory](cref:Meziantou.Framework.FullPath.CreateParentDirectory) returns nothing and takes no options.

## MFFP0023: Use FullPath.Parent instead of Directory.GetParent

`Directory.GetParent(fullPath)` returns a `DirectoryInfo`, where `fullPath.Parent` returns a [FullPath](cref:Meziantou.Framework.FullPath). The rule has no code fix: replace the call by hand, and use [FullPath](cref:Meziantou.Framework.FullPath) where the code used the `DirectoryInfo`.

## MFFP0024: Use the FullPath equivalent of Path.GetTempPath or Environment.GetFolderPath

The rule reports every call to `Path.GetTempPath()` and to both overloads of `Environment.GetFolderPath`. The fix calls [FullPath.GetTempPath()](cref:Meziantou.Framework.FullPath.GetTempPath) or [FullPath.GetFolderPath](cref:Meziantou.Framework.FullPath.GetFolderPath) with the same arguments.

- `Path.GetTempPath()` ends with a directory separator; [FullPath.GetTempPath()](cref:Meziantou.Framework.FullPath.GetTempPath) does not. Code that concatenates strings to the result must combine paths instead: the fix is not offered for it.
- For a folder that does not exist on the platform, [FullPath.GetFolderPath](cref:Meziantou.Framework.FullPath.GetFolderPath) returns the empty path, which converts to the same empty string.
