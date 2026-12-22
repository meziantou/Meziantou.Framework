using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>A file that the tool can modify.</summary>
/// <param name="path">Path of the file, as shown to the user</param>
/// <param name="actualPath">Path of the file, after following the links</param>
internal abstract class UpdateNode(string path, FullPath actualPath, RootFolder root)
{
    public string Path { get; } = path;
    public FullPath ActualPath { get; } = actualPath;
    public RootFolder Root { get; } = root;

    /// <summary>The files that must be updated before this one, because this one references them.</summary>
    public List<UpdateNode> Dependencies { get; } = [];

    /// <summary>The path of the file that contains the references.</summary>
    public abstract string SourcePath { get; }

    /// <summary>The number of references of the file.</summary>
    public int ReferenceCount { get; set; }

    /// <summary>Gets the references of the file, with the path and the root of the file that contains each one.</summary>
    public abstract Task<IReadOnlyCollection<(string SourcePath, string Reference, RootFolder Root)>> GetReferencesAsync();

    public abstract Task<UpdateResult> RenderAsync(ContentLoader loader, EndOfLineOption defaultEol, CancellationToken cancellationToken);

    public abstract string GetOutdatedMessage();
    public abstract string GetUpToDateMessage();
    public abstract string GetUpdatingMessage();
    public abstract string GetErrorMessage(string message);
}
