using System.Buffers;
using System.IO.Compression;

namespace Meziantou.Framework.WebPlatform.Compression;

/// <summary>
/// The decoders of the content codings of the compression dictionaries (https://www.rfc-editor.org/rfc/rfc9842#section-4):
/// <c>dcb</c> (Brotli, RFC 7932, with the dictionary as a raw prefix) and <c>dcz</c> (Zstandard, RFC 8878, with the
/// dictionary as a raw content dictionary). The encoded data start with a header that has the SHA-256 hash of the dictionary.
/// </summary>
internal static class DictionaryDecompressor
{
    /// <summary>The length of the SHA-256 hash of the dictionary in the header of the encoded data.</summary>
    public const int HashLength = 32;

    // https://www.rfc-editor.org/rfc/rfc9842#section-4.1 and #section-4.2: the magic numbers of the headers
    private static ReadOnlySpan<byte> BrotliMagic => [0xFF, 0x44, 0x43, 0x42];

    private static ReadOnlySpan<byte> ZstandardMagic => [0x5E, 0x2A, 0x4D, 0x18, 0x20, 0x00, 0x00, 0x00];

    /// <summary>Whether a content coding is one of the dictionary content codings (<c>dcb</c> or <c>dcz</c>).</summary>
    public static bool IsDictionaryCoding(string coding) => coding is "dcb" or "dcz";

    /// <summary>
    /// Decodes data encoded with a dictionary content coding. The hash of the header must be the SHA-256 hash of the dictionary.
    /// </summary>
    /// <param name="coding">The content coding: <c>dcb</c> or <c>dcz</c>.</param>
    /// <param name="data">The encoded data, with their header.</param>
    /// <param name="dictionary">The dictionary.</param>
    /// <param name="dictionaryHash">The SHA-256 hash of the dictionary.</param>
    /// <param name="maxLength">The maximum length of the decoded data.</param>
    /// <returns>The decoded data.</returns>
    /// <exception cref="InvalidDataException">The data are not valid, or the hash of their header is not the one of the dictionary.</exception>
    public static byte[] Decompress(string coding, ReadOnlySpan<byte> data, ReadOnlySpan<byte> dictionary, ReadOnlySpan<byte> dictionaryHash, int maxLength)
    {
        var magic = coding switch
        {
            "dcb" => BrotliMagic,
            "dcz" => ZstandardMagic,
            _ => throw new ArgumentOutOfRangeException(nameof(coding)),
        };

        if (data.Length < magic.Length + HashLength || !data.StartsWith(magic))
            throw new InvalidDataException("The header of the dictionary-compressed data is invalid");

        if (!data.Slice(magic.Length, HashLength).SequenceEqual(dictionaryHash))
            throw new InvalidDataException("The dictionary-compressed data were compressed with another dictionary");

        var payload = data[(magic.Length + HashLength)..];
        return coding == "dcb"
            ? DecompressBrotli(payload, dictionary, maxLength)
            : new ZstdDecoder().DecompressWithRawDictionary(payload, dictionary, maxLength);
    }

    /// <summary>Decodes a Brotli stream compressed with a raw prefix dictionary, see <see cref="BrotliDictionaryStream"/>.</summary>
    /// <exception cref="InvalidDataException">The stream is not valid, or its use of the dictionary is not supported.</exception>
    internal static byte[] DecompressBrotli(ReadOnlySpan<byte> stream, ReadOnlySpan<byte> dictionary, int maxLength)
    {
        if (OperatingSystem.IsBrowser())
            throw new InvalidDataException("Brotli is not supported in the browser");

        var input = stream;
        var limit = (long)maxLength;
        if (!dictionary.IsEmpty)
        {
            try
            {
                input = BrotliDictionaryStream.Create(stream, dictionary, out var maxDataLength);
                limit = dictionary.Length + Math.Min(maxLength, maxDataLength);
            }
            catch (NotSupportedException ex)
            {
                throw new InvalidDataException(ex.Message, ex);
            }
        }

        var output = new ArrayBufferWriter<byte>(Math.Max(dictionary.Length + (stream.Length * 4), 4096));
        using var decoder = new BrotliDecoder();
        while (true)
        {
            var status = decoder.Decompress(input, output.GetSpan(65536), out var consumed, out var written);
            output.Advance(written);
            input = input[consumed..];
            if (output.WrittenCount > limit)
                throw new InvalidDataException("The Brotli stream is too long for its dictionary");

            switch (status)
            {
                case OperationStatus.Done:
                    if (!input.IsEmpty)
                        throw new InvalidDataException("The Brotli stream has data after its end");

                    return output.WrittenSpan[dictionary.Length..].ToArray();

                case OperationStatus.DestinationTooSmall:
                    continue;

                default:
                    throw new InvalidDataException("The Brotli stream is invalid");
            }
        }
    }
}
