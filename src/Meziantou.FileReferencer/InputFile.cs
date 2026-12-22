using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>A file to process.</summary>
/// <param name="Path">Path of the file, as shown to the user</param>
/// <param name="InputFolder">The folder given on the command line, or the one of the file given on the command line</param>
internal sealed record InputFile(string Path, FullPath InputFolder);
