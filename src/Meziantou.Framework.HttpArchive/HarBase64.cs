namespace Meziantou.Framework.HttpArchive;

internal static class HarBase64
{
    public static bool TryDecode(string text, [NotNullWhen(true)] out byte[]? bytes)
    {
        // This is the exact length when the text has no white space, and an upper bound otherwise
        var length = text.Length / 4 * 3;
        if (length > 0 && text[^1] is '=')
        {
            length -= text[^2] is '=' ? 2 : 1;
        }

        var buffer = new byte[length];
        if (Convert.TryFromBase64String(text, buffer, out var written))
        {
            bytes = written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
            return true;
        }

        bytes = null;
        return false;
    }
}
