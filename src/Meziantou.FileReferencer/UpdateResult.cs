namespace Meziantou.FileReferencer;

/// <summary>The result of the update of a file, before it is written.</summary>
/// <param name="Content">The new content, or <see langword="null"/> when the file does not change</param>
/// <param name="Output">The messages for the standard output</param>
/// <param name="Error">The messages for the standard error</param>
internal sealed record UpdateResult(byte[]? Content, string Output, string Error, bool HasErrors)
{
    public bool HasSameContent(UpdateResult other)
    {
        if (Content is null || other.Content is null)
            return Content is null && other.Content is null;

        return Content.AsSpan().SequenceEqual(other.Content);
    }
}
