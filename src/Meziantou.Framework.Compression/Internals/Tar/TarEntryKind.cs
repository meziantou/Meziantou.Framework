namespace Meziantou.Framework.Compression.Internals.Tar;

internal enum TarEntryKind
{
    File,
    Directory,
    SymbolicLink,
    HardLink,
}
