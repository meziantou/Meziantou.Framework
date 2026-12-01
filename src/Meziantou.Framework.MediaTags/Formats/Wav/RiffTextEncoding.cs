using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Formats.Wav;

/// <summary>Gets the encoding of the INFO texts, which the CSET chunk declares.</summary>
internal static class RiffTextEncoding
{
    public const string ChunkId = "CSET";

    /// <returns>The encoding, or <see langword="null"/> when the code page is not supported.</returns>
    public static Encoding? Get(List<RiffChunk> chunks)
    {
        if (chunks.Find(chunk => chunk.Id is ChunkId)?.Data is not { Length: >= 2 } data)
            return Encoding.Latin1;

        var codePage = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (codePage == 0)
            return Encoding.Latin1;

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
