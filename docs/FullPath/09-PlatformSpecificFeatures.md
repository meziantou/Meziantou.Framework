---
title: Platform-specific features
description: Reserved device names, names that end with a dot or a space and extended-length paths on Windows, Windows known folders, and showing a file in the file manager.
---

## Reserved device names on Windows

On Windows, a path that contains a reserved device name, such as `CON`, `PRN`, `AUX`, `NUL`, `COM1` or `LPT1`, with or without an extension, does not name a file: `NUL.txt` opens the null device. `Value`, `ToString()` and the conversion to `string` return such paths with the `\\?\` prefix, so the file APIs open the file:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_ReservedDeviceNames;format=md-fenced-code-block;dedent=true -->
```csharp
FullPath file = FullPath.FromPath(@"C:\logs\NUL.txt");

// Value adds the \\?\ prefix, so the file APIs open the file instead of the NUL device
Assert.Equal(@"\\?\C:\logs\NUL.txt", file.Value);
Assert.Equal(@"C:\logs\NUL.txt", file.RawValue);
```
<!-- endref -->

The path keeps its folder: `C:\logs\NUL` is a file of `C:\logs`, where `Path.GetFullPath` returns the device, `\\.\NUL`. A device name without a folder, such as `NUL`, is the device.

[RawValue](cref:Meziantou.Framework.FullPath.RawValue) returns the path without the prefix. Use it to show the path to a user, or for an API that handles the device names itself. On the other operating systems, `Value` and [RawValue](cref:Meziantou.Framework.FullPath.RawValue) are the same.

## Names that end with a dot or a space on Windows

The Windows file APIs remove the dots and the spaces at the end of a name: `C:\temp\a.` opens `C:\temp\a`. [FromPath](cref:Meziantou.Framework.FullPath.FromPath) does the same, so an ordinary path always names the file that Windows opens.

A file can still have such a name, for instance when it was created from another operating system. An extended path (`\\?\`) names it, and so does [FromFileSystemInfo](cref:Meziantou.Framework.FullPath.FromFileSystemInfo). [FullPath](cref:Meziantou.Framework.FullPath) then keeps the name, and `Value` returns an extended path:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_TrailingDot;format=md-fenced-code-block;dedent=true -->
```csharp
// An ordinary path is normalized like the file APIs do
FullPath ordinary = FullPath.FromPath(@"C:\temp\a.");
Assert.Equal(@"C:\temp\a", ordinary.Value);

// An extended path keeps the name, and Value names the same file
FullPath exact = FullPath.FromPath(@"\\?\C:\temp\a.");
Assert.Equal("a.", exact.Name);
Assert.Equal(@"\\?\C:\temp\a.", exact.Value);
Assert.NotEqual(ordinary, exact);
```
<!-- endref -->

- [RawValue](cref:Meziantou.Framework.FullPath.RawValue) has no prefix, so it names another file: do not give it to a file API, and do not create a path from it.
- The text that you combine with a path is an ordinary path: `folder / "a."` is `folder / "a"`.

## Extended-length paths on Windows

[ToWindowsExtendedPath](cref:Meziantou.Framework.FullPath.ToWindowsExtendedPath) returns the path with the `\\?\` prefix, which lets the Windows file APIs accept paths longer than 260 characters. A UNC path becomes `\\?\UNC\server\share\…`. Conversely, [FromPath](cref:Meziantou.Framework.FullPath.FromPath) removes the prefix when the path has the same meaning without it:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_WindowsExtendedPath;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal(@"\\?\C:\temp\test.txt", FullPath.FromPath(@"C:\temp\test.txt").ToWindowsExtendedPath());
Assert.Equal(@"\\?\UNC\server\share\file.txt", FullPath.FromPath(@"\\server\share\file.txt").ToWindowsExtendedPath());

// FromPath removes the prefix
Assert.Equal(@"C:\temp\test.txt", FullPath.FromPath(@"\\?\C:\temp\test.txt").Value);
Assert.Equal(@"\\server\share\file.txt", FullPath.FromPath(@"\\?\UNC\server\share\file.txt").Value);
```
<!-- endref -->

- [ToWindowsExtendedPath](cref:Meziantou.Framework.FullPath.ToWindowsExtendedPath) throws a `PlatformNotSupportedException` on the other operating systems.
- The paths that have no ordinary spelling, such as `\\?\Volume{…}\folder`, keep their prefix.
- [FromPath](cref:Meziantou.Framework.FullPath.FromPath) also resolves the `.` and `..` segments and the `/` separators of an extended path, which Windows does not do. The result never goes above the drive, the share or the volume.
- On Linux and macOS, `\` is a valid file name character: [FromPath](cref:Meziantou.Framework.FullPath.FromPath) does not treat `\\?\` as a prefix there.

## Known folders

On Windows, [FullPath.GetKnownFolderPath](cref:Meziantou.Framework.FullPath.GetKnownFolderPath) returns the path of a known folder, such as the Downloads folder, which `Environment.SpecialFolder` does not cover:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=KnownFolder_Example;format=md-fenced-code-block;dedent=true -->
```csharp
// Get path to Downloads folder
FullPath downloadsPath = FullPath.GetKnownFolderPath(KnownFolder.Downloads);
Assert.False(downloadsPath.IsEmpty);

// Get path to Documents folder
FullPath documentsPath = FullPath.GetKnownFolderPath(KnownFolder.Documents);
Assert.False(documentsPath.IsEmpty);
```
<!-- endref -->

- The [KnownFolder](cref:Meziantou.Framework.KnownFolder) class lists the folders as static properties. Each one has a [Name](cref:Meziantou.Framework.KnownFolder.Name), a [FolderId](cref:Meziantou.Framework.KnownFolder.FolderId), a [FolderType](cref:Meziantou.Framework.KnownFolder.FolderType) and a [DefaultPath](cref:Meziantou.Framework.KnownFolder.DefaultPath).
- The environment variables of the folder path are expanded.
- The method throws a `Win32Exception` when Windows cannot return the folder.

## Show a file in the file manager

[OpenInExplorer](cref:Meziantou.Framework.FullPath.OpenInExplorer) opens the file manager and selects the file or the folder: File Explorer on Windows, Finder on macOS. It throws a `PlatformNotSupportedException` on the other operating systems, and an `InvalidOperationException` on the empty path.
