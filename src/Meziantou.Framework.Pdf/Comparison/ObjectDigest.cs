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

    public static string Compute(PdfObject value)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var count = 0;
        Append(hash, value, depth: 0, visited, ref count);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Append(IncrementalHash hash, PdfObject value, int depth, HashSet<PdfObject> visited, ref int count)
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
                AppendDictionary(hash, dictionary, depth, visited, ref count);
                break;

            case PdfStream stream:
                hash.AppendData("S"u8);
                ReadOnlyMemory<byte> encoded = default;
                try
                {
                    encoded = stream.EncodedData;
                }
                catch (PdfException)
                {
                }

                var isDecoded = TryDecode(encoded, stream.Dictionary, stream.DecodeLimits, out var data);
                AppendDictionary(hash, stream.Dictionary, depth, visited, ref count, skipFilters: isDecoded);
                hash.AppendData(data.Span);
                break;

            case PdfArray array:
                hash.AppendData("["u8);
                foreach (var item in array)
                {
                    Append(hash, item, depth + 1, visited, ref count);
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

    private static void AppendDictionary(IncrementalHash hash, PdfDictionary dictionary, int depth, HashSet<PdfObject> visited, ref int count, bool skipFilters = false)
    {
        hash.AppendData("<"u8);
        // In the order of the keys: the order a writer chose does not change the object
        foreach (var (key, item) in dictionary.OrderBy(entry => entry.Key.Value, StringComparer.Ordinal))
        {
            // The length depends on the filters a writer chose, not on the object
            if (key == PdfNames.Length || (skipFilters && (key == PdfNames.Filter || key == PdfNames.DecodeParms || key == PdfNames.DP || key == PdfNames.DL)))
                continue;

            hash.AppendData(Encoding.UTF8.GetBytes("/" + key.Value + " "));
            Append(hash, item, depth + 1, visited, ref count);
        }

        hash.AppendData(">"u8);
    }
}
