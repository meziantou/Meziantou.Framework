using System.IO.Pipelines;

namespace Meziantou.Framework.Bencode;

public sealed class BencodeDocument
{
    public BencodeDocument(BencodeValue root)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
    }

    public BencodeValue Root { get; }

    public static BencodeDocument Parse(ReadOnlySpan<byte> data)
    {
        var value = BencodeDecoder.Parse(data);
        return new BencodeDocument(value);
    }

    public static async ValueTask<BencodeDocument> ParseAsync(PipeReader reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var value = await BencodePipeReaderDecoder.ParseAsync(reader, cancellationToken).ConfigureAwait(false);
        return new BencodeDocument(value);
    }

    public static async ValueTask<BencodeDocument> ParseAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            return await ParseAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    public byte[] ToArray()
    {
        return Root.ToUtf8ByteArray(canonical: true);
    }

    /// <summary>Encodes the document canonically to a stream as it goes, without encoding it whole in memory. The stream is left open and is not flushed.</summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <remarks>
    /// Do not modify the values of the document until the returned task completes. When the operation fails or is canceled,
    /// the start of the document may already be written to the stream.
    /// </remarks>
    public ValueTask WriteToAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        return Root.WriteToAsync(stream, canonical: true, cancellationToken);
    }
}
