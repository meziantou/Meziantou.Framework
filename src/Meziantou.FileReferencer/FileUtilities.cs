using System.Text;

namespace Meziantou.FileReferencer;

internal static class FileUtilities
{
    private const int CandidateScanBufferSize = 8192;

    public static async Task<bool> ContainsReferenceCandidateAsync(string path, bool includeXmlDocReferences, CancellationToken cancellationToken)
    {
        const string ReferenceMarker = "reference:";
        const string ShortReferenceMarker = "ref:";
        var maxMarkerLength = includeXmlDocReferences ? XmlDocReferenceUpdater.NamespaceUri.Length : ReferenceMarker.Length;
        var buffer = new char[CandidateScanBufferSize + maxMarkerLength - 1];
        var carryLength = 0;

        using var reader = new StreamReader(path);
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(carryLength, CandidateScanBufferSize), cancellationToken);
            if (read == 0)
                return false;

            var content = buffer.AsSpan(0, carryLength + read);
            if (content.Contains(ShortReferenceMarker, StringComparison.OrdinalIgnoreCase) ||
                content.Contains(ReferenceMarker, StringComparison.OrdinalIgnoreCase) ||
                (includeXmlDocReferences && content.Contains(XmlDocReferenceUpdater.NamespaceUri, StringComparison.Ordinal)))
            {
                return true;
            }

            carryLength = Math.Min(maxMarkerLength - 1, content.Length);
            content[^carryLength..].CopyTo(buffer);
        }
    }

    /// <summary>Gets the text of a file. The bytes that are not valid in the encoding of the file are replaced.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, out Encoding encoding)
    {
        encoding = GetEncoding(bytes);
        return encoding.GetString(bytes[encoding.Preamble.Length..]);
    }

    /// <summary>Gets the bytes of a text file, including the byte order mark of the encoding.</summary>
    public static byte[] Encode(string content, Encoding encoding)
    {
        return [.. encoding.Preamble, .. encoding.GetBytes(content)];
    }

    /// <summary>Gets the encoding from the byte order mark of the file. A file without a byte order mark is in UTF-8.</summary>
    private static Encoding GetEncoding(ReadOnlySpan<byte> bytes)
    {
        // The UTF-32 little-endian byte order mark starts with the UTF-16 little-endian one
        return bytes switch
        {
            [0xef, 0xbb, 0xbf, ..] => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            [0xff, 0xfe, 0, 0, ..] => new UTF32Encoding(bigEndian: false, byteOrderMark: true),
            [0, 0, 0xfe, 0xff, ..] => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            [0xff, 0xfe, ..] => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            [0xfe, 0xff, ..] => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
    }
}
