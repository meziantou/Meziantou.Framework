namespace Meziantou.Framework.InlineSnapshotTesting;

internal enum SourceFileLineMapAccuracy
{
    /// <summary>The file changed in an unknown way since the build, so the lines cannot be converted.</summary>
    Unknown,

    /// <summary>The PDB does not tell which version of the file was compiled: the file is assumed to be the compiled one when the process first reads it.</summary>
    Assumed,

    /// <summary>All the edits made since the build are known.</summary>
    Exact,
}
