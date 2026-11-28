using System.Text;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Helpers;

internal static class TomlErrorText
{
    private const int MaxInputBytesInMessage = 400;

    // Input text quoted in an error message: control characters are escaped, invalid UTF-8 is replaced, and long text is truncated
    public static string ToPrintable(ReadOnlySpan<byte> text)
    {
        var truncated = false;
        if (text.Length > MaxInputBytesInMessage)
        {
            text = text[..MaxInputBytesInMessage];
            truncated = true;
        }

        return Encoding.UTF8.GetString(text).ToPrintableInputText() + (truncated ? "..." : "");
    }

    public static int GetFirstInvalidUtf8Index(ReadOnlySpan<byte> text)
    {
        var index = 0;
        while (index < text.Length)
        {
            var status = System.Text.Rune.DecodeFromUtf8(text[index..], out _, out var consumed);
            if (status != System.Buffers.OperationStatus.Done)
            {
                return index;
            }

            index += consumed;
        }

        return 0;
    }
}
