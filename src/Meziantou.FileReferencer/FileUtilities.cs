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

    public static Encoding GetEncoding(string path)
    {
        var fs = File.OpenRead(path);
        try
        {
            return GetEncoding(fs);
        }
        finally
        {
            fs.Dispose();
        }
    }

    public static Encoding GetEncoding(Stream stream)
    {
        var bom = new byte[4];
        var readCount = stream.ReadAtLeast(bom, 4, throwOnEndOfStream: false);

        if (readCount >= 3 && bom is [0x2b, 0x2f, 0x76, ..])
#pragma warning disable SYSLIB0001 // Type or member is obsolete
            return Encoding.UTF7;
#pragma warning restore SYSLIB0001

        if (readCount >= 3 && bom is [0xef, 0xbb, 0xbf, ..])
            return Encoding.UTF8;

        // The UTF-32 little-endian BOM starts with the UTF-16 little-endian BOM
        if (readCount >= 4 && bom is [0xff, 0xfe, 0, 0])
            return Encoding.UTF32;

        if (readCount >= 4 && bom is [0, 0, 0xfe, 0xff])
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true);

        if (readCount >= 2 && bom is [0xff, 0xfe, ..])
            return Encoding.Unicode; //UTF-16LE

        if (readCount >= 2 && bom is [0xfe, 0xff, ..])
            return Encoding.BigEndianUnicode; //UTF-16BE

        return Encoding.Default;
    }
}
