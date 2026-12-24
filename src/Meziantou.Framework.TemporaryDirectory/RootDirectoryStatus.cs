using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>The status of an entry of the file system, read without following a symbolic link.</summary>
/// <param name="Kind">The kind of the entry.</param>
/// <param name="Mode">The permissions of the entry.</param>
/// <param name="Owner">The owner of the entry.</param>
/// <param name="GroupId">The identifier of the group of the entry, or <see langword="null"/> when it is unknown.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RootDirectoryStatus(RootDirectoryKind Kind, UnixFileMode Mode, RootDirectoryOwner Owner, uint? GroupId = null);
