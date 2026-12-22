using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>A file that is a copy of another one, defined in a <c>FileReferences.json</c> file.</summary>
internal sealed class CopyNode(string manifestPath, string fileName, string reference, FullPath actualPath, RootFolder root) : UpdateNode(fileName, actualPath, root)
{
    public string Reference => reference;
    public override string SourcePath => manifestPath;

    public override Task<IReadOnlyCollection<string>> GetReferencesAsync() => Task.FromResult<IReadOnlyCollection<string>>([reference]);

    public override async Task<UpdateResult> RenderAsync(ContentLoader loader, EndOfLineOption defaultEol, CancellationToken cancellationToken)
    {
        try
        {
            var content = await loader.LoadBytesAsync(manifestPath, reference, Root, cancellationToken);
            var isUpToDate = File.Exists(ActualPath) && (await File.ReadAllBytesAsync(ActualPath, cancellationToken)).AsSpan().SequenceEqual(content);
            return new UpdateResult(isUpToDate ? null : content, Output: "", Error: "", HasErrors: false);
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
