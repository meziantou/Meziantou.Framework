namespace Meziantou.Framework.MediaTags.Formats.Mp4;

/// <summary>Decodes the text of a QuickTime record that has a Macintosh language code, whose encoding is the one of the script of the language.</summary>
internal static class MacintoshText
{
    /// <returns>The text, or <see langword="null"/> when the encoding of the language is not supported or the text is not valid in it.</returns>
    public static string? Decode(int language, ReadOnlySpan<byte> text)
    {
        var codePage = GetCodePage(language);
        if (codePage is 0)
            return null;

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)?.GetString(text);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Gets the code page of the language, or 0 when there is none. 10000 is Mac OS Roman, which the caller decodes.</summary>
    public static int GetCodePage(int language) => language switch
    {
        >= 0 and <= 9 or 13 or 16 or 34 or 35 or 36 or (>= 128 and <= 131) => 10000, // Roman
        11 => 10001, // Japanese
        19 => 10002, // Traditional Chinese
        23 => 10003, // Korean
        12 or 20 => 10004, // Arabic and Urdu
        10 or 41 => 10005, // Hebrew and Yiddish
        14 => 10006, // Greek
        32 or 42 or 43 or 44 or 46 => 10007, // Russian, Serbian, Macedonian, Bulgarian and Byelorussian
        33 => 10008, // Simplified Chinese
        37 => 10010, // Romanian
        45 => 10017, // Ukrainian
        22 => 10021, // Thai
        24 or 25 or 26 or 27 or 28 or 38 or 39 => 10029, // Central Europe
        15 or 30 => 10079, // Icelandic and Faroese
        17 => 10081, // Turkish
        18 or 40 => 10082, // Croatian and Slovenian
        _ => 0,
    };
}
