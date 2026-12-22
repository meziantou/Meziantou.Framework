using System.Text;
using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>A file that is a copy of another one, defined in a <c>FileReferences.json</c> file.</summary>
internal sealed class CopyNode(string manifestPath, string fileName, string reference, FullPath actualPath, RootFolder root) : UpdateNode(fileName, actualPath, root)
{
    public string Reference => reference;
    public override string SourcePath => manifestPath;

    /// <summary>The other references that define the same file. They must have the same content.</summary>
    public List<CopyNode> Duplicates { get; } = [];

    public override Task<IReadOnlyCollection<(string SourcePath, string Reference, RootFolder Root)>> GetReferencesAsync()
    {
        return Task.FromResult<IReadOnlyCollection<(string, string, RootFolder)>>([.. Duplicates.Prepend(this).Select(node => (node.SourcePath, node.Reference, node.Root))]);
    }

    public override async Task<UpdateResult> RenderAsync(ContentLoader loader, EndOfLineOption defaultEol, CancellationToken cancellationToken)
    {
        try
        {
            var content = await loader.LoadBytesAsync(manifestPath, reference, Root, cancellationToken);
            var isUpToDate = File.Exists(ActualPath) && (await File.ReadAllBytesAsync(ActualPath, cancellationToken)).AsSpan().SequenceEqual(content);
            var errors = new StringBuilder();
            foreach (var duplicate in Duplicates)
            {
                try
                {
                    var duplicateContent = await loader.LoadBytesAsync(duplicate.SourcePath, duplicate.Reference, duplicate.Root, cancellationToken);
                    if (!content.AsSpan().SequenceEqual(duplicateContent))
                    {
                        errors.AppendLine(duplicate.GetErrorMessage($"the content is different from the one of the reference {reference}, defined in {manifestPath} for the same file"));
                    }
                }
                catch (ReferenceException ex)
                {
                    errors.AppendLine(duplicate.GetErrorMessage(ex.Message));
                }
            }

            return new UpdateResult(isUpToDate ? null : content, Output: "", errors.ToString(), HasErrors: errors.Length > 0);
        }
        catch (Exception ex) when (ex is ReferenceException or IOException or UnauthorizedAccessException)
        {
            return new UpdateResult(Content: null, Output: "", GetErrorMessage(ex.Message) + Environment.NewLine, HasErrors: true);
        }
    }

    public override string GetOutdatedMessage() => $"File {ActualPath} is not up to date with reference {reference}";
    public override string GetUpToDateMessage() => $"File {Path} is already up to date";
    public override string GetUpdatingMessage() => $"Updating file {Path} with reference {reference}";
    public override string GetErrorMessage(string message) => $"Error in file {manifestPath}: cannot update file {Path} with reference {reference}: {message}";
}
