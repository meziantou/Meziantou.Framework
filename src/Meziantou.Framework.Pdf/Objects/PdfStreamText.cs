using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Pdf.Objects;

/// <summary>
/// The texts of the text streams (ISO 32000-2, 7.9.3), which hold the long texts: values of fields, scripts. The objects
/// that refer to the same stream share its text while one of them uses it.
/// </summary>
internal static class PdfStreamText
{
    private static readonly ConditionalWeakTable<PdfStream, CachedText> Cache = [];

    /// <summary>Decodes the text of a stream.</summary>
    /// <exception cref="PdfException">The stream cannot be decoded.</exception>
    public static string Read(PdfStream stream)
    {
        var key = new CachedText(stream.EncodedData, stream.DataVersion, stream.Filters, stream.Dictionary.GetResolved(PdfNames.DecodeParms), new WeakReference<string>(target: null!));
        if (Cache.TryGetValue(stream, out var cached) && cached.Matches(key) && cached.Text.TryGetTarget(out var text))
            return text;

        text = PdfString.FromBytes(stream.GetDecodedData()).ToText();
        key.Text.SetTarget(text);
        Cache.AddOrUpdate(stream, key);
        return text;
    }

    /// <summary>The text of a stream, and what it was decoded from.</summary>
    private sealed record CachedText(ReadOnlyMemory<byte> EncodedData, int DataVersion, IReadOnlyList<PdfName> Filters, PdfObject? DecodeParameters, WeakReference<string> Text)
    {
        public bool Matches(CachedText other)
        {
            return EncodedData.Equals(other.EncodedData)
                && DataVersion == other.DataVersion
                && Filters.SequenceEqual(other.Filters)
                && ReferenceEquals(DecodeParameters, other.DecodeParameters);
        }
    }
}
