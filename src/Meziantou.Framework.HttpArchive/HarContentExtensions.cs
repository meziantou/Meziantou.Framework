namespace Meziantou.Framework.HttpArchive;

/// <summary>Provides helper methods for working with HAR response content payloads.</summary>
public static class HarContentExtensions
{
    /// <summary>Gets the raw payload bytes represented by the HAR content.</summary>
    /// <param name="content">The HAR content.</param>
    /// <param name="rawData">The decoded raw bytes if available.</param>
    /// <returns>
    /// <see langword="true" /> when payload bytes are available; otherwise, <see langword="false" />.
    /// Returns <see langword="false" /> when the text is not valid for the declared
    /// <see cref="HarContent.Encoding"/>, or when that encoding is not understood, rather than reporting the
    /// undecoded text as the payload.
    /// </returns>
    /// <remarks>
    /// A text without an <see cref="HarContent.Encoding"/> is returned as UTF-8, whatever the charset of the
    /// <see cref="HarContent.MimeType"/>. The converted <see cref="HttpResponseMessage"/> uses this charset instead.
    /// </remarks>
    public static bool TryGetRawData(this HarContent? content, [NotNullWhen(true)] out byte[]? rawData)
    {
        if (content?.Text is null)
        {
            rawData = null;
            return false;
        }

        if (!string.IsNullOrEmpty(content.Encoding))
        {
            if (!string.Equals(content.Encoding, "base64", StringComparison.OrdinalIgnoreCase))
            {
                rawData = null;
                return false;
            }

            return HarBase64.TryDecode(content.Text, out rawData);
        }

        rawData = Encoding.UTF8.GetBytes(content.Text);
        return true;
    }
}
