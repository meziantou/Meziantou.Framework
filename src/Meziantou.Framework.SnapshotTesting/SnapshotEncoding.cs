namespace Meziantou.Framework.SnapshotTesting;

/// <summary>Converts the text of a snapshot to UTF-8.</summary>
internal static class SnapshotEncoding
{
    // Unlike Encoding.UTF8, the encoder does not replace the unpaired surrogates with U+FFFD without a trace
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Encodes a text to UTF-8. UTF-8 cannot represent an unpaired surrogate, so it is written as its escape sequence,
    /// such as <c>\ud800</c>: two strings with different unpaired surrogates do not have the same snapshot.
    /// </summary>
    public static byte[] GetBytes(string text)
    {
        try
        {
            return Utf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            return Utf8.GetBytes(EscapeUnpairedSurrogates(text));
        }
    }

    private static string EscapeUnpairedSurrogates(string text)
    {
        var result = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsSurrogate(c))
            {
                result.Append(c);
            }
            else if (i + 1 < text.Length && char.IsSurrogatePair(c, text[i + 1]))
            {
                result.Append(c).Append(text[i + 1]);
                i++;
            }
            else
            {
                result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
        }

        return result.ToString();
    }
}
