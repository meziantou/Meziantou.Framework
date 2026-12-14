using System.Globalization;
using System.Text;
using Meziantou.FuzzTesting;

namespace Meziantou.Framework.Fuzzing;

/// <summary>
/// Converts the bytes of an input to a text that can be any sequence of UTF-16 code units, unpaired surrogates included:
/// valid UTF-8 decodes as usual, a surrogate encoded as UTF-8 (<c>ED A0..BF 80..BF</c>, as in WTF-8) decodes to that
/// surrogate, and every other invalid byte <c>b</c> decodes to the unpaired surrogate <c>U+DC00 + b</c>. The seeds stay
/// readable UTF-8 files while the fuzzer can still reach unpaired surrogates. The <see cref="string"/> parameters of the targets
/// are decoded the same way (<see cref="LosslessStringsAttribute"/>, set by fuzz/Directory.Build.targets).
/// </summary>
public static class FuzzText
{
    public static string Decode(ReadOnlySpan<byte> data) => LosslessUtf8Encoding.Instance.GetString(data);

    /// <summary>Encodes a text so that <see cref="Decode"/> returns it unchanged: UTF-8, with unpaired surrogates encoded as three bytes.</summary>
    public static byte[] Encode(string text) => LosslessUtf8Encoding.Instance.GetBytes(text);

    /// <summary>Quotes a text for a message, escaping the control characters, the backslash, the quote and the unpaired surrogates.</summary>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var builder = new StringBuilder(text.Length + 2);
        builder.Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append(@"\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (char.IsControl(c) || char.IsSurrogate(c))
                    {
                        builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
