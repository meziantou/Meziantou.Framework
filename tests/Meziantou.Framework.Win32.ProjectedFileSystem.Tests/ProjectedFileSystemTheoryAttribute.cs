using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>A theory that is skipped when ProjFS is not available, like <see cref="ProjectedFileSystemFactAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.All)]
public sealed class ProjectedFileSystemTheoryAttribute : TheoryAttribute
{
    public ProjectedFileSystemTheoryAttribute([CallerFilePath] string sourceFilePath = "", [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = new ProjectedFileSystemFactAttribute(sourceFilePath, sourceLineNumber).Skip;
    }
}
