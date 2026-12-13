namespace Meziantou.Framework.MediaTags.Benchmarks;

internal static class BenchmarkTags
{
    public static MemoryStream Write(byte[] file, MediaTagInfo tags, MediaFormat format)
    {
        using var input = new MemoryStream(file);
        var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, tags, format);
        if (!result.IsSuccess)
            throw new InvalidOperationException(result.ErrorMessage);

        return output;
    }

    public static MediaTagInfo Read(Stream stream, MediaFormat format)
    {
        stream.Position = 0;
        var result = MediaFile.ReadTags(stream, format);
        if (!result.IsSuccess || result.Value.Title is null)
            throw new InvalidOperationException("The tags are not read");

        return result.Value;
    }
}
