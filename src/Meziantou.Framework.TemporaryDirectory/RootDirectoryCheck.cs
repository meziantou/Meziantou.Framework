namespace Meziantou.Framework;

/// <summary>The result of the checks of a root directory.</summary>
internal enum RootDirectoryCheck
{
    Valid,
    Missing,
    SymbolicLink,
    NotADirectory,
    OwnedByAnotherUser,
    AccessibleByOtherUsers,
}
