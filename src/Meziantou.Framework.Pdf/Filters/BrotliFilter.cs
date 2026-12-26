using System.Buffers;
using System.IO.Compression;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Filters;

/// <summary>
/// The <c>BrotliDecode</c> filter: Brotli data (RFC 7932), with the predictors of <c>FlateDecode</c>. It is an extension of
/// PDF 2.0 the PDF Association prepares, which some producers already write.
/// </summary>
/// <remarks>As with <see cref="FlateFilter"/>, damaged data gives the bytes decoded before the damage.</remarks>
internal static class BrotliFilter
{
    private static readonly PdfName DictionaryName = PdfName.Create("D");

    /// <summary>Decodes Brotli data.</summary>
    /// <param name="input">The data.</param>
    /// <param name="parameters">The parameters of the filter.</param>
    /// <param name="limit">The maximum length of the decoded data.</param>
    /// <exception cref="InvalidPdfContentException">The data is not Brotli data.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The data needs a shared dictionary.</exception>
    /// <exception cref="PdfResourceLimitException">The decoded data exceeds the limit.</exception>
    public static byte[] Decode(ReadOnlyMemory<byte> input, PdfDictionary? parameters, long limit)
    {
        if (parameters?.GetResolved(DictionaryName) is PdfStream)
            throw new UnsupportedPdfFeatureException("The BrotliDecode data uses a shared dictionary: it is not supported");

        var output = new BoundedOutput(limit, (int)Math.Min(Math.Max(256L, input.Length * 4L), int.MaxValue));
        var source = input.Span;
        Span<byte> probe = stackalloc byte[1];

        // Not a using declaration: its variable is read-only, and the decoder is a structure that keeps its state
        var decoder = new BrotliDecoder();
        try
        {
            while (true)
            {
                var free = output.GetFreeSpan();
                var isFull = free.IsEmpty;
                var status = decoder.Decompress(source, isFull ? probe : free, out var consumed, out var written);
                source = source[consumed..];
                if (!isFull)
                {
                    output.Advance(written);
                }
                else if (written > 0)
                {
                    // The data has reached the limit, and there is more
                    output.Write(probe[0]); // Throws the limit error
                }

                if (status == OperationStatus.DestinationTooSmall)
                    continue;

                if (status != OperationStatus.Done && output.Length == 0 && input.Length > 0)
                    throw new InvalidPdfContentException("The BrotliDecode data is not valid");

                return output.ToArray();
            }
        }
        finally
        {
            decoder.Dispose();
        }
    }
}
