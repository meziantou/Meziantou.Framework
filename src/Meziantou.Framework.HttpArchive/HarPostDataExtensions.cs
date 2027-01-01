using System.Text.Json;

namespace Meziantou.Framework.HttpArchive;

/// <summary>Provides helper methods for working with HAR post data payloads.</summary>
public static class HarPostDataExtensions
{
    /// <summary>Default extension field name used to store the post data encoding.</summary>
    public const string DefaultEncodingExtensionName = "x-meziantou-encoding";

    /// <summary>Gets the raw payload bytes represented by the HAR post data.</summary>
    /// <param name="postData">The HAR post data.</param>
    /// <param name="rawData">The decoded raw bytes if available.</param>
    /// <param name="encodingExtensionName">The extension field name containing the encoding metadata.</param>
    /// <returns>
    /// <see langword="true" /> when payload bytes are available; otherwise, <see langword="false" />.
    /// Returns <see langword="false" /> when the text is not valid for the declared encoding, or when the
    /// declared encoding is not understood, rather than reporting the undecoded text as the payload.
    /// </returns>
    /// <remarks>
    /// A text without an encoding is returned as UTF-8, whatever the charset of the <see cref="HarPostData.MimeType"/>.
    /// The converted <see cref="HttpRequestMessage"/> uses this charset instead. It holds the same bytes as this method for a
    /// base64 text, when the encoding is in the <see cref="DefaultEncodingExtensionName"/> field.
    /// </remarks>
    public static bool TryGetRawData(this HarPostData? postData, [NotNullWhen(true)] out byte[]? rawData, string encodingExtensionName = DefaultEncodingExtensionName)
    {
        if (postData?.Text is null)
        {
            rawData = null;
            return false;
        }

        if (TryGetEncoding(postData, encodingExtensionName, out var encoding))
        {
            if (!string.Equals(encoding, "base64", StringComparison.OrdinalIgnoreCase))
            {
                rawData = null;
                return false;
            }

            return HarBase64.TryDecode(postData.Text, out rawData);
        }

        rawData = Encoding.UTF8.GetBytes(postData.Text);
        return true;
    }

    internal static bool TryGetEncoding(HarPostData postData, string encodingExtensionName, out string? encoding)
    {
        if (postData.ExtensionData is not null &&
            postData.ExtensionData.TryGetValue(encodingExtensionName, out var value) &&
            value.ValueKind is JsonValueKind.String)
        {
            try
            {
                encoding = value.GetString();
            }
            catch (InvalidOperationException)
            {
                // The value holds invalid UTF-8 or an unpaired surrogate: this is not a known encoding
                encoding = null;
            }

            return true;
        }

        encoding = null;
        return false;
    }
}
