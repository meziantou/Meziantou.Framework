namespace Meziantou.Framework;

/// <summary>The result of the checks of a root directory, or of a directory above it.</summary>
internal enum RootDirectoryCheck
{
    Valid,
    Missing,
    SymbolicLink,
    NotADirectory,
    OwnedByAnotherUser,
    AccessibleByOtherUsers,
    WritableByOtherUsers,
}
