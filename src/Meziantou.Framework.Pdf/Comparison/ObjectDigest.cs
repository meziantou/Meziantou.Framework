using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// A digest of an object and of the objects it refers to, independent of their object numbers and of the lossless
/// compression of their streams.
/// </summary>
internal static class ObjectDigest
{
    private const int MaxDepth = 32;
    private const int MaxObjects = 10_000;

    /// <summary>Computes the digest of an object.</summary>
    /// <param name="value">The object.</param>
    /// <param name="streams">
    /// The digests of the data of the streams already read, when the digests of many objects that can refer to the same
    /// streams are computed: the data of a stream is then replaced by its digest, which gives another digest than without it.
    /// </param>
    public static string Compute(PdfObject value, Dictionary<PdfStream, string>? streams = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var count = 0;
        Append(hash, value, depth: 0, visited, streams, ref count);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Append(IncrementalHash hash, PdfObject value, int depth, HashSet<PdfObject> visited, Dictionary<PdfStream, string>? streams, ref int count)
    {
        if (depth > MaxDepth || ++count > MaxObjects)
        {
            hash.AppendData("!"u8);
            return;
        }

        if (value is PdfReference reference)
        {
            try
            {
                value = reference.Resolve();
            }
            catch (PdfException)
            {
                value = PdfNull.Instance;
            }
        }

        switch (value)
        {
            case PdfDictionary or PdfArray or PdfStream when !visited.Add(value):
                // A cycle, or an object already hashed: its content is not hashed again
                hash.AppendData("@"u8);
                break;

            case PdfDictionary dictionary:
                AppendDictionary(hash, dictionary, depth, visited, streams, ref count);
                break;

            case PdfStream stream:
                hash.AppendData("S"u8);
                if (streams is not null)
                {
                    // The filters are hashed with the data
                    AppendDictionary(hash, stream.Dictionary, depth, visited, streams, ref count, skipFilters: true);
                    hash.AppendData(Encoding.ASCII.GetBytes(ComputeData(stream, streams)));
                    break;
                }

                ReadOnlyMemory<byte> encoded = default;
                try
                {
                    encoded = stream.EncodedData;
                }
                catch (PdfException)
                {
                }

                var isDecoded = TryDecode(encoded, stream.Dictionary, stream.DecodeLimits, out var data);
                AppendDictionary(hash, stream.Dictionary, depth, visited, streams, ref count, skipFilters: isDecoded);
                hash.AppendData(data.Span);
                break;

            case PdfArray array:
                hash.AppendData("["u8);
                foreach (var item in array)
                {
                    Append(hash, item, depth + 1, visited, streams, ref count);
                }

                hash.AppendData("]"u8);
                break;

            case PdfString text:
                hash.AppendData("("u8);
                hash.AppendData(text.Bytes.Span);
                hash.AppendData(")"u8);
                break;

            default:
                hash.AppendData(Encoding.UTF8.GetBytes(value.ToString() + " "));
                break;
        }
    }

    /// <summary>Computes the digest of the decoded data of a stream, or gets it when it is known.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="streams">The digests of the data of the streams already read.</param>
    public static string ComputeData(PdfStream stream, Dictionary<PdfStream, string> streams)
    {
        if (streams.TryGetValue(stream, out var digest))
            return digest;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadOnlyMemory<byte> encoded = default;
        try
        {
            encoded = stream.EncodedData;
        }
        catch (PdfException)
        {
        }

        if (!TryDecode(encoded, stream.Dictionary, stream.DecodeLimits, out var data))
        {
            var filters = new PdfDictionary();
            foreach (var key in (ReadOnlySpan<PdfName>)[PdfNames.Filter, PdfNames.DecodeParms, PdfNames.DP])
            {
                if (stream.Dictionary[key] is { } value)
                {
                    filters[key] = value;
                }
            }

            hash.AppendData(Encoding.ASCII.GetBytes(Compute(filters)));
        }

        hash.AppendData(data.Span);
        digest = Convert.ToHexStringLower(hash.GetHashAndReset());
        streams.Add(stream, digest);
        return digest;
    }

    /// <summary>
    /// Decodes the lossless filters of data, so that the data does not depend on the compression a writer chose. The data of
    /// a JPEG or JPEG 2000 image, which can be lossy, is the file of the image after the name of its filter.
    /// </summary>
    /// <returns><see langword="true"/> when the filters are decoded; otherwise the data is the encoded data, and its filters must be compared too.</returns>
    public static bool TryDecode(ReadOnlyMemory<byte> encoded, PdfDictionary dictionary, PdfDecodeLimits limits, out ReadOnlyMemory<byte> data)
    {
        data = encoded;
        try
        {
            var filters = PdfFilterPipeline.GetFilters(dictionary);
            if (filters.Count == 0)
                return true;

            // An image filter is the last one; the data of several of them is not decoded
            if (filters.SkipLast(1).Any(filter => PdfFilterPipeline.IsImageFilter(filter.Name)))
                return false;

            var last = filters[^1].Name;
            var isImageFile = last == PdfNames.DCTDecode || last == PdfNames.JPXDecode;
            var decoded = PdfFilterPipeline.Decode(encoded, dictionary, limits, stopBeforeImageFilters: isImageFile, out _);
            data = isImageFile ? (byte[])[.. Encoding.ASCII.GetBytes(last.Value + " "), .. decoded] : decoded;
            return true;
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static void AppendDictionary(IncrementalHash hash, PdfDictionary dictionary, int depth, HashSet<PdfObject> visited, Dictionary<PdfStream, string>? streams, ref int count, bool skipFilters = false)
    {
        hash.AppendData("<"u8);
        // In the order of the keys: the order a writer chose does not change the object
        foreach (var (key, item) in dictionary.OrderBy(entry => entry.Key.Value, StringComparer.Ordinal))
        {
            // The length depends on the filters a writer chose, not on the object
            if (key == PdfNames.Length || (skipFilters && (key == PdfNames.Filter || key == PdfNames.DecodeParms || key == PdfNames.DP || key == PdfNames.DL)))
                continue;

            hash.AppendData(Encoding.UTF8.GetBytes("/" + key.Value + " "));
            Append(hash, item, depth + 1, visited, streams, ref count);
        }

        hash.AppendData(">"u8);
    }
}
