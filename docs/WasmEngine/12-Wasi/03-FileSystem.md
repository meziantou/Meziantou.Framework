---
title: File system
description: Give a WASI program directories on the disk or in memory, and keep it inside them.
---

A WASI program has no access to the files of your machine: it accesses only the preopened directories of [PreopenedDirectories](cref:Meziantou.Framework.WasmEngine.Wasi.WasiOptions.PreopenedDirectories), the file descriptors 3, 4, ... in their order. A [WasiPreopenedDirectory](cref:Meziantou.Framework.WasmEngine.Wasi.WasiPreopenedDirectory) has the path the program sees, such as `/` or `/data`, and a [WasiFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiFileSystem) that holds its files. The C library of WASI opens the absolute paths of the program in the preopened directory whose path starts them, so a program that opens `/data/input.txt` reads the file `input.txt` of the directory preopened as `/data`.

## A directory of the disk

[WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) gives the program the files of a directory:

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiContextTests.cs;region=Wasi_HostFileSystem;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();

// A command that creates the file "output.txt" in its preopened directory (file descriptor 3) and writes "Done"
var module = runtime.Compile(WasmRuntime.WatToWasm("""
    (module
      (import "wasi_snapshot_preview1" "path_open" (func $path_open (param i32 i32 i32 i32 i32 i64 i64 i32 i32) (result i32)))
      (import "wasi_snapshot_preview1" "fd_write" (func $fd_write (param i32 i32 i32 i32) (result i32)))
      (import "wasi_snapshot_preview1" "fd_close" (func $fd_close (param i32) (result i32)))
      (import "wasi_snapshot_preview1" "proc_exit" (func $proc_exit (param i32)))
      (memory (export "memory") 1)
      (data (i32.const 64) "output.txt")
      (data (i32.const 96) "Done")
      (func (export "_start")
        (local $errno i32)
        ;; Create or truncate the file (oflags creat | trunc = 9) with the right to write it (fd_write = 64)
        (local.set $errno (call $path_open (i32.const 3) (i32.const 1) (i32.const 64) (i32.const 10)
          (i32.const 9) (i64.const 64) (i64.const 0) (i32.const 0) (i32.const 16)))
        (if (local.get $errno) (then (call $proc_exit (local.get $errno))))
        (i32.store (i32.const 0) (i32.const 96))
        (i32.store (i32.const 4) (i32.const 4))
        (drop (call $fd_write (i32.load (i32.const 16)) (i32.const 0) (i32.const 1) (i32.const 20)))
        (drop (call $fd_close (i32.load (i32.const 16))))))
    """));

// The module sees the directory as "/": it cannot access the files outside of it
using var wasi = new WasiContext(new WasiOptions
{
    PreopenedDirectories = [new WasiPreopenedDirectory("/", new WasiHostFileSystem(directory))],
});

using var store = runtime.CreateStore();
var instance = store.Instantiate(module, wasi.DefineImports(store));

Assert.Equal(0, wasi.Run(instance));
Assert.Equal("Done", File.ReadAllText(Path.Combine(directory, "output.txt")));
```
<!-- endref -->

- Pass `isReadOnly: true` to the constructor to let the program only read the files: the changes fail with `rofs`.
- The program can open a file for synchronized writes (`sync`, `dsync` or `rsync`): each write is then flushed to the disk before the call returns, which is slow.
- The program can delete or rename a file it has open. Windows does not let it rename a directory whose files are open.
- The hard links are supported on Windows (NTFS and ReFS), Linux, macOS and FreeBSD, and fail with `notsup` elsewhere (the browser) and on the file systems without hard links (FAT). A hard link never follows a symbolic link: the program cannot link a file outside of the directory through a symbolic link. Two hard links of a file have the same serial number (`ino`), and the status of a file gives its number of links (`nlink`).
- Windows lets only the administrators and the developer mode create symbolic links: elsewhere, `path_symlink` fails with `perm`.
- Set [AllowSymbolicLinkCreation](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.AllowSymbolicLinkCreation) to `false` to stop the program from creating symbolic links: `path_symlink` fails with `notsup`. Do it when the programs of your machine read the directory and follow its links (see [The sandbox](#the-sandbox)).

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiContextTests.cs;region=Wasi_HostFileSystemWithoutSymbolicLinks;format=md-fenced-code-block;dedent=true -->
```csharp
// The programs of the machine read this directory and follow its links: the module cannot create links
var files = new WasiHostFileSystem(directory) { AllowSymbolicLinkCreation = false };

var exception = Assert.Throws<WasiException>(() => files.CreateSymbolicLink("link", "file.txt"));
Assert.Equal(WasiErrno.NotSupported, exception.Errno);
```
<!-- endref -->

### Limits for a program that you do not trust

By default, a program can write as many bytes and create as many files as the disk holds. For a program that you do not trust, set [MaxSize](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.MaxSize) and [MaxEntryCount](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.MaxEntryCount), with the limits of the [options](02-GettingStarted.md#limits):

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiContextTests.cs;region=Wasi_UntrustedProgram;format=md-fenced-code-block;dedent=true -->
```csharp
// The program can add 10 MiB and 1,000 files to the directory, and cannot create links
var files = new WasiHostFileSystem(directory)
{
    MaxSize = 10 * 1024 * 1024,
    MaxEntryCount = 1000,
    AllowSymbolicLinkCreation = false,
};

// Its output is kept in memory: the writes beyond 1 MiB fail
using var output = new MemoryStream();
using var wasi = new WasiContext(new WasiOptions
{
    StandardOutput = output,
    MaxOutputSize = 1024 * 1024,
    MaxOpenFiles = 100,
    PreopenedDirectories = [new WasiPreopenedDirectory("/", files)],
});
```
<!-- endref -->

- [MaxSize](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.MaxSize) limits the bytes that the program adds to the files of the directory, and those of the targets of its symbolic links: a write, a truncation or a link beyond fails with `nospc`. The files that the directory already holds do not count. The bytes that the program truncates or deletes are given back, once the last name of the file is deleted and its last file descriptor is closed. A sparse file counts for its whole size.
- [MaxEntryCount](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.MaxEntryCount) limits the number of files, directories and links that the program adds: a new entry beyond fails with `nospc`. An entry that the program deletes is given back.
- The limits belong to the [WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) object: the programs that share it share them, and a new object counts from zero, even for the same directory.

## Files in memory

[WasiInMemoryFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem) holds the files in memory: it works on every platform, including the browser, and keeps the program away from the disk. Prepare the files with [AddFile](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.AddFile), [AddDirectory](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.AddDirectory) and [AddSymbolicLink](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.AddSymbolicLink), and read the results with [ReadAllBytes](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.ReadAllBytes):

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiContextTests.cs;region=Wasi_InMemoryFileSystem;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();

// A command that copies the file "input.txt" of its preopened directory (file descriptor 3) to its standard output
var module = runtime.Compile(WasmRuntime.WatToWasm("""
    (module
      (import "wasi_snapshot_preview1" "path_open" (func $path_open (param i32 i32 i32 i32 i32 i64 i64 i32 i32) (result i32)))
      (import "wasi_snapshot_preview1" "fd_read" (func $fd_read (param i32 i32 i32 i32) (result i32)))
      (import "wasi_snapshot_preview1" "fd_write" (func $fd_write (param i32 i32 i32 i32) (result i32)))
      (import "wasi_snapshot_preview1" "proc_exit" (func $proc_exit (param i32)))
      (memory (export "memory") 1)
      (data (i32.const 64) "input.txt")
      (func (export "_start")
        (local $errno i32)
        ;; Open the file with the right to read it (fd_read = 2): the new file descriptor is at 16
        (local.set $errno (call $path_open (i32.const 3) (i32.const 1) (i32.const 64) (i32.const 9)
          (i32.const 0) (i64.const 2) (i64.const 0) (i32.const 0) (i32.const 16)))
        (if (local.get $errno) (then (call $proc_exit (local.get $errno))))
        ;; Read up to 256 bytes at 1024, and write them to the standard output
        (i32.store (i32.const 0) (i32.const 1024))
        (i32.store (i32.const 4) (i32.const 256))
        (drop (call $fd_read (i32.load (i32.const 16)) (i32.const 0) (i32.const 1) (i32.const 20)))
        (i32.store (i32.const 4) (i32.load (i32.const 20)))
        (drop (call $fd_write (i32.const 1) (i32.const 0) (i32.const 1) (i32.const 24)))))
    """));

// The files of the module are in memory: the host prepares them, and reads them after the run
var files = new WasiInMemoryFileSystem();
files.AddFile("input.txt", "Hello from a file"u8);

using var output = new MemoryStream();
using var wasi = new WasiContext(new WasiOptions
{
    StandardOutput = output,
    PreopenedDirectories = [new WasiPreopenedDirectory("/", files)],
});

using var store = runtime.CreateStore();
var instance = store.Instantiate(module, wasi.DefineImports(store));

Assert.Equal(0, wasi.Run(instance));
Assert.Equal("Hello from a file", Encoding.UTF8.GetString(output.ToArray()));
```
<!-- endref -->

- The files hold their bytes in memory, so the file system limits the memory that the program can use:
  - [MaxSize](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.MaxSize) limits the bytes of all the files and of the targets of the symbolic links, 256 MiB by default: a write, a truncation or a link beyond fails with `nospc`. The bytes of a file are released when its last name is deleted and its last file descriptor is closed.
  - [MaxEntryCount](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.MaxEntryCount) limits the number of files, directories and links, 100,000 by default: a new entry beyond fails with `nospc`.
  - [MaxFileSize](cref:Meziantou.Framework.WasmEngine.Wasi.WasiInMemoryFileSystem.MaxFileSize) limits the size of a file: a write beyond fails with `fbig`.

  The files that the host adds count in the limits, but the methods of the host never fail because of them. Lower the limits when the program is not trusted.
- The hard links and the symbolic links are supported.

## The sandbox

WASI resolves the paths of the program before it calls the file system, so that the program cannot reach the files outside of its directories:

- The absolute paths fail with `notcapable`: the C library of WASI converts them to paths relative to a preopened directory.
- A path is relative to the directory of its file descriptor, and cannot leave it: `../file` fails with `notcapable`, even when the directory is inside a preopened directory.
- WASI follows the symbolic links itself, with the same rule: a link that leaves the directory, or whose target is absolute, fails with `notcapable`. A chain of more than 32 links fails with `loop`. The program cannot create a link whose target is absolute (`perm`), including a drive or a share on Windows (`C:/`, `//server/share`).
- The file descriptor of a directory always designates the directory that the program opened. In memory, and on Linux and macOS (64-bit processes), it holds the directory itself: it follows the directory when it is moved. On the other platforms, and with [your own file system](#your-own-file-system), it holds the path of the directory, which WASI checks from the root before each use: when the program removes or renames the directory, the operations on the descriptor fail with `noent`, or with `notcapable` when a symbolic link is at the path.
- [WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) never lets the operating system follow a symbolic link: a path that goes through a link, or that opens or lists a link, fails with `notcapable`.
- It refuses to create a link that climbs above the directory (`perm`), as the programs of your machine would follow it. The `..` of the target are followed from the location of the link, through the links before them, as the operating system does: with a link `self` to `.` at the root, `self/../file` is refused. A target with a `..` after an entry that does not exist, or that is not a directory, is refused too, as the program could create a link there later. The same check applies to a link that the program moves, or gives a hard link, in another directory.
- This check holds when the link is created or moved. The program can later move the directory that holds the link, or replace a directory of its target with another link, and the link then climbs above the directory for the programs of your machine: set [AllowSymbolicLinkCreation](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem.AllowSymbolicLinkCreation) to `false` when they follow the links of a directory that an untrusted program can change. The program itself never leaves the directory.
- The paths are UTF-8 without null characters (`ilseq`, `inval`), and 4,096 bytes at most, as the targets of the links (`nametoolong`). A name has 255 characters at most, and a path goes through 1,024 directories at most (`nametoolong`).
- The resolution of a path checks the interruption of the store at each entry (see [Limits, interruption and compilation](../06-LimitsAndInterruption.md)).
- On Linux and macOS (64-bit processes), a FIFO or a socket of the directory cannot be opened (`notsup`, or `nxio` when the operating system refuses it): the program would wait for another process.
- On Windows, [WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) also rejects the names that Windows would read differently (`\`, `:`, `*`, `?`, `"`, `<`, `>`, `|`, the control characters, the device names such as `CON` or `NUL`, and the names that end with a dot or a space).

### The other processes of your machine

On Windows, Linux and macOS (64-bit processes), [WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) never uses the full path of a file. Each operation starts from an open directory (the preopened directory, or the one of the file descriptor), and opens each directory of the path relative to the previous one without following the links (`NtCreateFile` with `FILE_OPEN_REPARSE_POINT`, `openat` with `O_NOFOLLOW`), and acts on the last name relative to the last directory. A process of your machine that replaces a directory with a link during the operation cannot make it leave the directory: the operation fails, or acts on the directory that it opened.

On the other platforms (the browser, FreeBSD, the 32-bit processes), the operations use the full paths: each directory of a path is checked before the operation, but the check and the operation are not atomic. A process that replaces a directory with a link between the two could let the program access the target of the link. Do not give the program a directory that untrusted processes can change there. A symbolic link is moved by the `rename` of the platform: moving it to another file system (a mount point inside the directory) fails with `xdev`, instead of copying the file that it points to.

On Windows, a file that is a reparse point but not a link (a file of OneDrive, a deduplicated file) is opened through its file system filter, then checked to be the file that WASI checked before: it is created or truncated only after this check, so a process that replaces it with a link in between cannot make WASI create or truncate the target of the link.

[WasiContext](cref:Meziantou.Framework.WasmEngine.Wasi.WasiContext) opens the preopened directory at its first use, and keeps it open until it is disposed: when a process of your machine moves the directory, the program still uses it at its new place. A component keeps it open as long as it holds a descriptor of it, until its store is disposed at the latest.

## Your own file system

Derive from [WasiFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiFileSystem) to give the program other files, such as the entries of an archive or a database. Its methods receive canonical paths: relative to its root, separated by `/`, without `.`, `..` or empty segments, and already resolved by WASI: the entries before the last one are directories, never symbolic links. Throw a [WasiException](cref:Meziantou.Framework.WasmEngine.Wasi.WasiException) to return a precise [WasiErrno](cref:Meziantou.Framework.WasmEngine.Wasi.WasiErrno) to the program; the other exceptions of I/O are converted to the closest code.

A rename over an existing file calls [Replace](cref:Meziantou.Framework.WasmEngine.Wasi.WasiFileSystem.Replace), which deletes the destination and then moves the source by default. Override it to replace the file in one operation, as [WasiHostFileSystem](cref:Meziantou.Framework.WasmEngine.Wasi.WasiHostFileSystem) does, so that a move that fails does not lose the destination.

Set [WasiFileStat.Inode](cref:Meziantou.Framework.WasmEngine.Wasi.WasiFileStat.Inode) to the serial number of the file when the file system has one, other than 0:

- WASI recognizes the hard links of a file, and a file that another one replaced, only with this number. When it is 0, two descriptors are the same object (`is-same-object`) when the program opened them with the same path.
- When the names ignore the case, a rename that only changes the case of a name calls [Move](cref:Meziantou.Framework.WasmEngine.Wasi.WasiFileSystem.Move) with two paths of the same entry, whose name it changes.
