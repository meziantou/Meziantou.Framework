using System.Buffers;
using System.IO.Compression;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Filters;

/// <summary>
/// The <c>BrotliDecode</c> filter: Brotli data (RFC 7932), with the predictors of <c>FlateDecode</c>. It is an extension of
/// PDF 2.0 published by the PDF Association, which is not in ISO 32000-2.
/// </summary>
/// <remarks>
/// <para>As with <see cref="FlateFilter"/>, damaged data gives the bytes decoded before the damage.</para>
/// <para>
/// The <c>/D</c> stream of the parameters is a dictionary: bytes that the data can copy as if they were before it. Only
/// raw dictionaries are supported, not the serialized ones of RFC 9841, nor the streams <see cref="BrotliDictionaryStream"/>
/// cannot rewrite.
/// </para>
/// </remarks>
internal static class BrotliFilter
{
    private static readonly PdfName DictionaryName = PdfName.Create("D");

    // RFC 9841, section 3.1: the magic number of a serialized dictionary
    private static ReadOnlySpan<byte> SerializedDictionaryMagic => [0x91, 0x00];

    /// <summary>Decodes Brotli data.</summary>
    /// <param name="input">The data.</param>
    /// <param name="parameters">The parameters of the filter.</param>
    /// <param name="limit">The maximum length of the decoded data, and of the dictionary.</param>
    /// <exception cref="InvalidPdfContentException">The data is not Brotli data, or the dictionary is not valid.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The data uses a dictionary in a way that is not supported.</exception>
    /// <exception cref="PdfResourceLimitException">The decoded data exceeds the limit.</exception>
    public static byte[] Decode(ReadOnlyMemory<byte> input, PdfDictionary? parameters, long limit)
    {
        var source = input.Span;
        var dictionaryLength = 0;
        var maxDataLength = long.MaxValue;
        if (parameters?.GetResolved(DictionaryName) is PdfStream dictionaryStream && DecodeDictionary(dictionaryStream, limit) is { Length: > 0 } dictionary)
        {
            try
            {
                source = BrotliDictionaryStream.Create(source, dictionary, out maxDataLength);
                dictionaryLength = dictionary.Length;
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidPdfContentException("The BrotliDecode data is not valid", ex);
            }
            catch (NotSupportedException ex)
            {
                throw new UnsupportedPdfFeatureException("The BrotliDecode data uses its dictionary in a way that is not supported", ex);
            }
        }

        var output = new BoundedOutput(limit, (int)Math.Min(Math.Max(256L, input.Length * 4L), int.MaxValue));
        Span<byte> probe = stackalloc byte[1];

        // Not a using declaration: its variable is read-only, and the decoder is a structure that keeps its state
        var decoder = new BrotliDecoder();
        try
        {
            SkipDictionary(ref decoder, ref source, dictionaryLength);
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

                if (output.Length > maxDataLength)
                    throw new UnsupportedPdfFeatureException("The BrotliDecode data is longer than the window it shares with its dictionary: it is not supported");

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

    private static byte[] DecodeDictionary(PdfStream stream, long limit)
    {
        // A dictionary compressed with a dictionary could need itself
        if (PdfFilterPipeline.GetFilters(stream.Dictionary).Any(filter => filter.Name == PdfNames.BrotliDecode && filter.Parameters?.GetResolved(DictionaryName) is PdfStream))
            throw new InvalidPdfContentException("The dictionary of the BrotliDecode data is compressed with a dictionary");

        var dictionary = PdfFilterPipeline.Decode(stream, limit);
        if (dictionary.AsSpan().StartsWith(SerializedDictionaryMagic))
            throw new UnsupportedPdfFeatureException("The BrotliDecode data uses a serialized dictionary (RFC 9841): it is not supported");

        return dictionary;
    }

    /// <summary>Decodes the dictionary, which the stream of <see cref="BrotliDictionaryStream"/> produces before the data.</summary>
    private static void SkipDictionary(ref BrotliDecoder decoder, ref ReadOnlySpan<byte> source, int length)
    {
        if (length == 0)
            return;

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(length, 1 << 16));
        try
        {
            while (length > 0)
            {
                _ = decoder.Decompress(source, buffer.AsSpan(0, Math.Min(length, buffer.Length)), out var consumed, out var written);
                if (consumed == 0 && written == 0)
                    throw new InvalidPdfContentException("The BrotliDecode data is not valid");

                source = source[consumed..];
                length -= written;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
