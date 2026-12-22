using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// A decoder of the data of an <see cref="LzmaInputBuffer"/>. The derived classes implement <see cref="Decode"/>, which never
/// reads the stream: the same decoder is used to read synchronously and asynchronously.
/// </summary>
internal abstract class LzmaInputDecoderStream(LzmaInputBuffer input) : ReadOnlyStreamBase
{
    /// <summary>The result of <see cref="Decode"/> when the decoder needs the bytes it asked for with <see cref="LzmaInputBuffer.IsBuffered"/>.</summary>
    public const int NeedsInput = -1;

    protected LzmaInputBuffer Input { get; } = input;

    /// <summary>Decodes the next bytes.</summary>
    /// <returns>The number of bytes, 0 at the end of the data, or <see cref="NeedsInput"/> when no byte can be decoded from the buffered input.</returns>
    internal abstract int Decode(Span<byte> buffer);

    protected sealed override int ReadCore(Span<byte> buffer)
    {
        while (true)
        {
            var read = Decode(buffer);
            if (read != NeedsInput)
                return read;

            Input.Fill();
        }
    }

    protected sealed override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            var read = Decode(buffer.Span);
            if (read != NeedsInput)
                return read;

            await Input.FillAsync(cancellationToken).ConfigureAwait(false);

            // The input may contain any number of units without data (empty members), and may never have to wait
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
