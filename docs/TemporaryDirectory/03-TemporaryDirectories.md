---
title: Temporary directories
description: Create files and folders in a temporary folder, keep paths inside it, pass it to other APIs and choose where it is created.
---

## Create files and folders

[TemporaryDirectory](cref:Meziantou.Framework.TemporaryDirectory) creates files and folders from paths relative to the temporary folder, and returns their [FullPath](cref:Meziantou.Framework.FullPath):

<!-- ref:../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs;region=TemporaryDirectory_Files;format=md-fenced-code-block;dedent=true -->
```csharp
using var directory = TemporaryDirectory.Create();

// The parent folders are created when needed
FullPath settings = directory.CreateTextFile("config/settings.json", "{}");
FullPath empty = directory.CreateEmptyFile("logs/app.log");
FullPath cache = directory.CreateDirectory("cache/images");

Assert.Equal(directory.FullPath / "config" / "settings.json", settings);
Assert.Equal(0, new FileInfo(empty).Length);
Assert.True(Directory.Exists(cache));

// GetFullPath and the / operator only compute a path: nothing is created
FullPath report = directory.GetFullPath("reports/today.txt");
Assert.Equal(directory / "reports" / "today.txt", report);
Assert.False(File.Exists(report));
```
<!-- endref -->

| Method | What it does |
| --- | --- |
| `CreateTextFile(relativePath, content)` | Writes a text file, replacing an existing one |
| `CreateTextFileAsync(relativePath, content, cancellationToken)` | The same, asynchronously |
| `CreateEmptyFile(relativePath)` | Creates an empty file, emptying an existing one |
| `CreateDirectory(relativePath)` | Creates a folder |
| `GetFullPath(relativePath)` | Returns the path, without creating anything |
| `/` operator | The same as [GetFullPath](cref:Meziantou.Framework.TemporaryDirectory.GetFullPath) |

- A relative path can contain several segments, separated by `/` or by the separator of the platform. The methods that create a file or a folder create the missing parent folders.
- [CreateTextFile](cref:Meziantou.Framework.TemporaryDirectory.CreateTextFile) and [CreateTextFileAsync](cref:Meziantou.Framework.TemporaryDirectory.CreateTextFileAsync) write the text as `File.WriteAllText` does, in UTF-8 without a byte order mark.

Asynchronous code can write files and dispose the folder asynchronously:

<!-- ref:../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs;region=TemporaryDirectory_FilesAsync;format=md-fenced-code-block;dedent=true -->
```csharp
await using var directory = TemporaryDirectory.Create();

var path = await directory.CreateTextFileAsync("data/notes.txt", "Hello");

Assert.Equal("Hello", await File.ReadAllTextAsync(path));
```
<!-- endref -->

## Paths stay inside the folder

Every method checks that the path resolves inside the temporary folder: a path with `..` segments that leave it, or a rooted path, throws an `ArgumentException`. A path that comes from test data cannot write outside the folder by mistake:

<!-- ref:../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs;region=TemporaryDirectory_StayInside;format=md-fenced-code-block;dedent=true -->
```csharp
using var directory = TemporaryDirectory.Create();

// A path that resolves outside the directory is rejected
Assert.Throws<ArgumentException>(() => directory.GetFullPath("../outside.txt"));
Assert.Throws<ArgumentException>(() => directory.CreateTextFile("data/../../outside.txt", "content"));

// So is a rooted path
var rootedPath = Path.Combine(Path.GetTempPath(), "outside.txt");
Assert.Throws<ArgumentException>(() => directory / rootedPath);
```
<!-- endref -->

`..` segments that stay inside the folder, such as `data/../output.txt`, are allowed.

## Pass the folder to other APIs

[TemporaryDirectory](cref:Meziantou.Framework.TemporaryDirectory) converts implicitly to `string`, to [FullPath](cref:Meziantou.Framework.FullPath) and to `DirectoryInfo`, so you can pass the instance itself where an API expects a folder:

<!-- ref:../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs;region=TemporaryDirectory_Conversions;format=md-fenced-code-block;dedent=true -->
```csharp
using var directory = TemporaryDirectory.Create();
directory.CreateEmptyFile("a.txt");
directory.CreateEmptyFile("b.txt");

// A TemporaryDirectory converts implicitly to string, FullPath and DirectoryInfo
string[] files = Directory.GetFiles(directory);
FullPath path = directory;
DirectoryInfo info = directory;

Assert.HasCount(2, files);
Assert.Equal(directory.FullPath, path);
Assert.Equal(directory.FullPath.Value, info.FullName);
```
<!-- endref -->

The [FullPath](cref:Meziantou.Framework.FullPath) property gives the path explicitly. It stays readable after the instance is disposed, although the folder no longer exists. See [FullPath](../FullPath/01-Introduction.md) to combine, compare and inspect the paths.

## Choose where the folder is created

By default, [TemporaryDirectory.Create](cref:Meziantou.Framework.TemporaryDirectory.Create) creates the folder in a `MezTD` folder of the temporary folder of the user (`Path.GetTempPath()`). Pass another folder to create it there instead:

<!-- ref:../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs;region=TemporaryDirectory_RootDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
// Create the directory in a folder of your choice instead of the shared one
FullPath root = FullPath.GetTempPath() / "MyApp.Tests";
using var directory = TemporaryDirectory.Create(root);

Assert.Equal(root, directory.FullPath.Parent);
```
<!-- endref -->

- The root folder is created if it does not exist, with the missing folders above it. It is not deleted: only the unique folder created in it is.
- The name of the unique folder is the UTC date and time (`yyyyMMdd_HHmmss`), an underscore and a GUID.
- On Linux and macOS, only the current user can access the root folder. The root folder must be a folder of the current user: [Create](cref:Meziantou.Framework.TemporaryDirectory.Create) throws an `UnauthorizedAccessException` when it belongs to another user, or when it is a symbolic link, even one that points to a folder of the current user, and an `IOException` when it is a file. When the root folder belongs to the current user and other users can access it, its permissions are tightened.
- On Linux and macOS, the folders above the root folder are checked too: see [the folders above the root folder](#the-folders-above-the-root-folder).

### The shared root folder on Linux

When the `TMPDIR` environment variable is not set, the temporary folder of every user of a Linux machine is `/tmp`, so the default root folder, `/tmp/MezTD`, is shared. Another user could create it first, as a folder of their own or as a symbolic link, to read or replace your temporary files. [Create](cref:Meziantou.Framework.TemporaryDirectory.Create) never uses such a root folder:

- It reads the root folder without following a symbolic link, and uses it only when it is a folder of the current user.
- It creates a missing root folder, then checks it again: a folder that another user created in the meantime is rejected.
- It never changes the permissions of the target of a symbolic link.

When another user created `/tmp/MezTD` first, [Create](cref:Meziantou.Framework.TemporaryDirectory.Create) throws an `UnauthorizedAccessException`. Set `TMPDIR` to a folder of your own, or pass a root folder of your own. On macOS, `TMPDIR` is usually a folder of the current user.

### The folders above the root folder

A user who can write to a folder can rename what it contains, and put something else in its place. On Linux and macOS, [Create](cref:Meziantou.Framework.TemporaryDirectory.Create) therefore checks every folder above the root folder, up to `/`, as `sshd` does for the keys of a user. Each one must:

- belong to the current user or to root,
- not be writable by other users, unless it has the sticky bit, as `/tmp` does: only the owner of a file or folder can then rename it. A folder that its group can write to is accepted when the current user is the only member of this group in `/etc/passwd` and `/etc/group`, which is the default on many Linux distributions. On Linux, it must not have an access control list (`setfacl`), which could name other users.

Otherwise, [Create](cref:Meziantou.Framework.TemporaryDirectory.Create) throws an `UnauthorizedAccessException` whose message names the folder. Symbolic links above the root folder are followed, such as `/tmp` on macOS, and the folders above their target are checked too. The missing folders are created so that only the current user can write to them. The access control lists of macOS are not read.

The usual root folders, such as `/tmp/MyApp` or a folder of your home folder, follow this rule. These ones do not:

| Root folder | What to do |
| --- | --- |
| Below a folder of `/tmp` that another user created, such as `/tmp/MyApp/Tests` | Use a folder directly in `/tmp` with a name of your own, or a folder of your home folder |
| In a container that runs as root, below a mounted folder that belongs to a user of the host | Use a folder of the container, such as `/tmp/MyApp` |
| Below a volume that every user can write to without the sticky bit, such as an `emptyDir` volume of Kubernetes mounted on `/tmp` | Set the sticky bit on the volume: with `mode: 01777` in the `emptyDir` volume when the cluster has the `EmptyDirVolumeMode` feature, or with `chmod +t /tmp` in an init container that runs as root. Or set `TMPDIR` to a folder outside the volume that only the current user can write to. A folder in the volume is rejected too |

On Android, iOS and tvOS, the system isolates the folders of each application, so the folders above the root folder are not checked.

### When the owner of a folder is not known

The owner of the folders is read with `statx` on Linux and `lstat` on macOS. In two cases, it is not known, and the permissions are the only check:

- With an older C library that has no `statx` function. Symbolic links are still rejected as a root folder, a root folder that other users can access is accepted only when the current user can tighten its permissions, and the folders above it must not be writable by other users.
- In a sandbox (Bubblewrap, Flatpak) or a rootless container (Podman, Toolbox) that does not give an identifier to every user of the host. The folders of these users, root included, all seem to belong to the user 65534 (`nobody`). A folder above the root folder that belongs to this user is accepted when the other users cannot write to it, or when it has the sticky bit. The root folder must still belong to the current user.

## Deletion

Disposing the instance ([Dispose](cref:Meziantou.Framework.TemporaryDirectory.Dispose) or [DisposeAsync](cref:Meziantou.Framework.TemporaryDirectory.DisposeAsync)) deletes the folder and everything it contains:

- Read-only files are deleted: their read-only attribute is removed first.
- A file that another process holds open is retried a few times, a short time apart, before the error is reported.
- A symbolic link in the folder is deleted as a link: the file or folder it points to is not deleted, and its permissions are not changed.
- On Windows, the files and folders that ordinary paths cannot name are deleted too, such as a folder named `NUL` or a name that ends with a dot. Other tools, such as Git, can create them.
- Disposing an instance twice does nothing. A folder created again at the same path, after the first disposal, is not deleted.
- After disposal, the methods that create or compute a path throw an `ObjectDisposedException`.

## Windows Explorer

On Windows, [OpenInExplorer](cref:Meziantou.Framework.TemporaryDirectory.OpenInExplorer) opens the folder in Windows Explorer, which helps to look at the files while debugging a test.
