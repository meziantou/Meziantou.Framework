using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// An encoder of <see cref="CodecStreamCore"/>, which writes its output to memory. It encodes by parts, so that the caller
/// copies the output between them. Disposing the encoder encodes the rest of the input and writes the end of the format.
/// </summary>
internal abstract class CodecEncoderStream : WriteOnlyStreamBase
{
    /// <summary>The maximum number of bytes of data of a part.</summary>
    private const int MaxPartLength = 1 << 18;

    /// <summary>Encodes a part of the data.</summary>
    /// <param name="data">The data.</param>
    /// <param name="consumed">The number of bytes that are encoded, or kept by the encoder: the caller gives the others to the next call.</param>
    /// <returns><see langword="false"/> when there is nothing more to do.</returns>
    public virtual bool EncodePart(ReadOnlySpan<byte> data, out int consumed)
    {
        consumed = Math.Min(data.Length, MaxPartLength);
        if (consumed == 0)
            return false;

        Write(data[..consumed]);
        return true;
    }

    /// <summary>Writes a part of the output that waits, before a call to <see cref="Stream.Flush"/> or <see cref="Stream.Dispose()"/>.</summary>
    /// <returns><see langword="false"/> when no output waits.</returns>
    public virtual bool FlushPart() => false;

    /// <summary>Gets a value indicating whether the encoder is disposed by <see cref="Abort"/>.</summary>
    private protected bool IsAborted { get; private set; }

    /// <summary>Disposes the encoder without encoding the rest of the input, nor writing the end of the format. It does nothing after <see cref="Stream.Dispose()"/>.</summary>
    public void Abort()
    {
        IsAborted = true;
        Dispose();
    }
}
