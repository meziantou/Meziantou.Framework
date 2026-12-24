namespace Meziantou.Framework;

/// <summary>The owner of an entry of the file system.</summary>
internal enum RootDirectoryOwner
{
    /// <summary>The owner cannot be read. It can be the current user.</summary>
    Unknown,

    /// <summary>A user who has no identifier in the user namespace of the process. It can be root, but not the current user.</summary>
    Unmapped,

    /// <summary>The effective user of the process.</summary>
    CurrentUser,

    /// <summary>The root user, when it is not the current user.</summary>
    Administrator,

    /// <summary>A user who is neither the current user nor root.</summary>
    AnotherUser,
}
