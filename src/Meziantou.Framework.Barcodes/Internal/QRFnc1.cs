namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// The FNC1 separators in the alphanumeric segments of the symbols that have a FNC1 mode indicator (ISO/IEC 18004, 7.4.8.2):
/// the alphanumeric mode has no GS character, so a <c>%</c> is a separator, and the <c>%</c> of the data is doubled. The byte
/// segments hold the GS character.
/// </summary>
internal static class QRFnc1
{
    public const char Separator = '\u001D';

    public static string Escape(string text)
    {
        return text.Replace("%", "%%", StringComparison.Ordinal).Replace(Separator, '%');
    }

    public static string Unescape(string text)
    {
        if (!text.Contains('%', StringComparison.Ordinal))
            return text;

        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not '%')
            {
                result.Append(text[i]);
            }
            else if (i + 1 < text.Length && text[i + 1] is '%')
            {
                result.Append('%');
                i++;
            }
            else
            {
                result.Append(Separator);
            }
        }

        return result.ToString();
    }
}
