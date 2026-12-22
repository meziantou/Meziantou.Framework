using System.Text;
using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>A file whose comments contain references.</summary>
internal sealed class DocumentNode(string path, FullPath actualPath, RootFolder root, byte[] originalContent, string originalText, Encoding encoding, ReferenceDocument document) : UpdateNode(path, actualPath, root)
{
    public override string SourcePath => Path;

    public override async Task<IReadOnlyCollection<(string SourcePath, string Reference, RootFolder Root)>> GetReferencesAsync()
    {
        return [.. (await document.GetReferencesAsync()).Select(reference => (Path, reference, Root))];
    }

    public override async Task<UpdateResult> RenderAsync(ContentLoader loader, EndOfLineOption defaultEol, CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (text, hasErrors) = await document.RenderAsync(defaultEol, async (filePath, reference, cancellationToken) => await loader.LoadTextAsync(filePath, reference, Root, cancellationToken), output, error, cancellationToken);
        if (text == originalText)
            return new UpdateResult(Content: null, output.ToString(), error.ToString(), hasErrors);

        // The characters that are not valid would be replaced in the whole file
        if (!FileUtilities.Encode(originalText, encoding).AsSpan().SequenceEqual(originalContent))
        {
            error.WriteLine(GetErrorMessage($"the file contains bytes that are not valid in {encoding.WebName}. Convert the file to UTF-8 to update its references"));
            return new UpdateResult(Content: null, output.ToString(), error.ToString(), HasErrors: true);
        }

        return new UpdateResult(FileUtilities.Encode(text, encoding), output.ToString(), error.ToString(), hasErrors);
    }

    public override string GetOutdatedMessage() => $"File {Path} is not up to date";
    public override string GetUpToDateMessage() => $"File {Path} is already up to date";
    public override string GetUpdatingMessage() => $"Updating file {Path}";
    public override string GetErrorMessage(string message) => $"Error in file {Path}: cannot update the file: {message}";
}
