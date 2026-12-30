using System.Buffers;
using System.Buffers.Binary;

namespace Meziantou.Framework.Barcodes.Internal;

internal static class DataAnalyzer
{
    private const string AlphanumericChars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    private static readonly SearchValues<char> AlphanumericSearchValues = SearchValues.Create(AlphanumericChars);

    private static readonly Encoding ShiftJis = GetShiftJisEncoding();

    private static readonly Encoding StrictShiftJis = Encoding.GetEncoding("shift_jis", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    // GBK, whose two-byte characters include the ones of GB 2312
    private static readonly Encoding StrictGb2312 = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    // The values of the ASCII characters in alphanumeric mode, or NotAlphanumeric
    private const byte NotAlphanumeric = 0xFF;

    private static readonly byte[] AlphanumericValues = CreateAlphanumericValues();

    // The values of the characters in Kanji mode plus 1, or 0 for the characters that cannot be encoded: an array for each
    // block of 256 consecutive characters, created on first use
    private static readonly ushort[]?[] KanjiValues = new ushort[]?[256];

    // The characters of the 13-bit values of the Kanji mode, or '\0' for the values that are not a single character: an array for
    // each block of 256 consecutive values, created on first use
    private static readonly char[]?[] KanjiCharacters = new char[]?[32];

    private static byte[] CreateAlphanumericValues()
    {
        var result = new byte[128];
        result.AsSpan().Fill(NotAlphanumeric);
        for (var i = 0; i < AlphanumericChars.Length; i++)
        {
            result[AlphanumericChars[i]] = (byte)i;
        }

        return result;
    }

    private static Encoding GetShiftJisEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Explicit fallbacks disable the best-fit mappings of the default encoder, which encodes characters that have no
        // Shift JIS code, such as U+00A2 (¢), as a similar one (0x8191, which decodes as U+FFE0 ￠). The symbol would then
        // not give back the original text, and two different texts would give the same symbol.
        return Encoding.GetEncoding("shift_jis", new EncoderReplacementFallback(""), new DecoderReplacementFallback(""));
    }

    public static EncodingMode DetermineMode(string data) => DetermineMode(data, allowKanji: true);

    public static EncodingMode DetermineMode(string data, bool allowKanji)
    {
        if (IsNumeric(data))
        {
            return EncodingMode.Numeric;
        }

        if (IsAlphanumeric(data))
        {
            return EncodingMode.Alphanumeric;
        }

        if (allowKanji && IsKanji(data))
        {
            return EncodingMode.Kanji;
        }

        return EncodingMode.Byte;
    }

    public static EncodingMode DetermineMode(ReadOnlySpan<byte> data)
    {
        _ = data;

        // Binary data always uses byte mode
        return EncodingMode.Byte;
    }

    public static InvalidOperationException CreateDataTooLongException(int minVersion, int maxVersion)
    {
        return (minVersion, maxVersion) switch
        {
            (1, 40) => new InvalidOperationException("The data is too long to be encoded in a QR code."),
            _ when minVersion == maxVersion => new InvalidOperationException($"The data is too long to be encoded in a QR code of version {maxVersion}."),
            _ => new InvalidOperationException($"The data is too long to be encoded in a QR code of version {minVersion} to {maxVersion}."),
        };
    }

    public static int GetAlphanumericValue(char c)
    {
        return IsAlphanumeric(c) ? AlphanumericValues[c] : throw new InvalidOperationException($"Character '{c}' is not valid in alphanumeric mode.");
    }

    private static bool IsNumeric(string data) => data.Length > 0 && !data.AsSpan().ContainsAnyExceptInRange('0', '9');

    private static bool IsAlphanumeric(string data) => data.Length > 0 && !data.AsSpan().ContainsAnyExcept(AlphanumericSearchValues);

    public static bool IsAlphanumeric(char c) => c < AlphanumericValues.Length && AlphanumericValues[c] is not NotAlphanumeric;

    /// <summary>
    /// Checks if a text without an ECI designator can be split into segments: its byte segments hold UTF-8 that readers
    /// decode by guessing the encoding of each segment, and a short UTF-8 segment can be guessed as another encoding
    /// (zbarimg reads "Café " as EUC-JP). The segments are safe when the text only has ASCII and Kanji characters.
    /// </summary>
    /// <param name="data">The text.</param>
    /// <param name="singleMode">The mode that encodes the whole text (<see cref="DetermineMode(string, bool)"/>).</param>
    public static bool CanSegmentWithoutEci(string data, EncodingMode singleMode)
    {
        if (singleMode is not EncodingMode.Byte || Ascii.IsValid(data))
            return true;

        foreach (var c in data)
        {
            if (!char.IsAscii(c) && !IsKanji(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Checks if the entire string can be encoded in Kanji mode.
    /// </summary>
    private static bool IsKanji(string data)
    {
        if (data.Length == 0)
        {
            return false;
        }

        foreach (var c in data)
        {
            if (!IsKanji(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Checks if a character can be encoded in Kanji mode, so that every reader gives it back.
    /// </summary>
    /// <remarks>
    /// The character must encode to 2 bytes in Shift JIS, in the QR Kanji ranges, and decode to itself. Readers decode
    /// Kanji mode with either the JIS X 0208 table or its Microsoft variant (code page 932, which .NET uses), so the
    /// character must also be in JIS X 0208 (the Microsoft extensions are not) and have the same code point in both tables.
    /// </remarks>
    public static bool IsKanji(char c) => GetKanjiValue(c) >= 0;

    /// <summary>
    /// Gets the 13-bit value of a character in Kanji mode (ISO/IEC 18004, 7.4.6), or -1 when <see cref="IsKanji(char)"/> is
    /// <see langword="false"/>.
    /// </summary>
    public static int GetKanjiValue(char c)
    {
        // Shift JIS encodes ASCII characters in a single byte
        if (char.IsAscii(c) || char.IsSurrogate(c))
        {
            return -1;
        }

        // Two threads may create the same array at the same time: they get equal arrays
        ref var block = ref KanjiValues[c >> 8];
        var values = Volatile.Read(ref block);
        if (values is null)
        {
            values = new ushort[256];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (ushort)(GetKanjiValueFromShiftJis((char)((c & 0xFF00) | i)) + 1);
            }

            Volatile.Write(ref block, values);
        }

        return values[c & 0xFF] - 1;
    }

    private static int GetKanjiValueFromShiftJis(char c)
    {
        Span<byte> bytes = stackalloc byte[4];
        var byteCount = ShiftJis.GetBytes(new ReadOnlySpan<char>(in c), bytes);
        if (byteCount != 2)
        {
            return -1;
        }

        var value = (bytes[0] << 8) | bytes[1];
        if (value is not ((>= 0x8140 and <= 0x9FFC) or (>= 0xE040 and <= 0xEBBF)))
        {
            return -1;
        }

        // The rows of JIS X 0208: 1 to 8 (symbols, letters, kana), 16 to 84 (kanji). Row 13 holds the NEC special characters.
        var row = ((bytes[0] - (bytes[0] <= 0x9F ? 0x81 : 0xC1)) * 2) + (bytes[1] >= 0x9F ? 2 : 1);
        if (row is (> 8 and < 16) or > 84)
        {
            return -1;
        }

        // The codes that readers decode to different characters, depending on their table: ― — \ ～ 〜 ‖ ∥ − － ¢ ￠ £ ￡ ¬ ￢
        if (value is 0x815C or 0x815F or 0x8160 or 0x8161 or 0x817C or 0x8191 or 0x8192 or 0x81CA)
        {
            return -1;
        }

        Span<char> decoded = stackalloc char[2];
        return ShiftJis.GetChars(bytes[..2], decoded) == 1 && decoded[0] == c ? GetKanjiValue(bytes[0], bytes[1]) : -1;
    }

    /// <summary>Gets the 13-bit value of a Shift JIS character of 2 bytes in Kanji mode (ISO/IEC 18004, 7.4.6).</summary>
    public static int GetKanjiValue(byte first, byte second)
    {
        var value = ((first << 8) | second) - (((first << 8) | second) is >= 0x8140 and <= 0x9FFC ? 0x8140 : 0xC140);
        return ((value >> 8) * 0xC0) + (value & 0xFF);
    }

    public static byte[] GetShiftJisBytes(string data)
    {
        return ShiftJis.GetBytes(data);
    }

    public static byte[] GetShiftJisBytes(ReadOnlySpan<char> data)
    {
        var result = new byte[ShiftJis.GetByteCount(data)];
        ShiftJis.GetBytes(data, result);
        return result;
    }

    public static byte[] GetGb2312Bytes(string data)
    {
        return StrictGb2312.GetBytes(data);
    }

    /// <summary>Decodes GB 2312 bytes, or returns <see langword="null"/> when they are not valid GB 2312.</summary>
    public static string? GetGb2312String(ReadOnlySpan<byte> bytes)
    {
        try
        {
            // The rows that GB 2312 does not define are private use characters
            var text = StrictGb2312.GetString(bytes);
            return text.AsSpan().ContainsAnyInRange('\uE000', '\uF8FF') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes a 13-bit value of the Kanji mode (ISO/IEC 18004, 7.4.6), or returns '\0' when it is not a single character in
    /// Shift JIS.
    /// </summary>
    public static char GetKanjiCharacter(int value)
    {
        // Two threads may create the same array at the same time: they get equal arrays
        ref var block = ref KanjiCharacters[value >> 8];
        var characters = Volatile.Read(ref block);
        if (characters is null)
        {
            characters = new char[256];
            Span<byte> bytes = stackalloc byte[2];
            Span<char> decoded = stackalloc char[4];
            for (var i = 0; i < characters.Length; i++)
            {
                GetShiftJisBytes((value & ~0xFF) | i, bytes);

                // The fallback skips the first byte when the pair is not a character: the second one can be a character of 1 byte
                if (ShiftJis.GetChars(bytes, decoded) is 1 && ShiftJis.GetByteCount(decoded[..1]) is 2)
                {
                    characters[i] = decoded[0];
                }
            }

            Volatile.Write(ref block, characters);
        }

        return characters[value & 0xFF];
    }

    /// <summary>Gets the Shift JIS code of a 13-bit value of the Kanji mode: the value is the code minus 0x8140 or 0xC140, in base 0xC0.</summary>
    public static void GetShiftJisBytes(int kanjiValue, Span<byte> bytes)
    {
        var code = ((kanjiValue / 0xC0) << 8) | (kanjiValue % 0xC0);
        code += code < 0x1F00 ? 0x8140 : 0xC140;
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)code);
    }

    /// <summary>Decodes Shift JIS bytes, or returns <see langword="null"/> when they are not valid Shift JIS.</summary>
    public static string? GetShiftJisString(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictShiftJis.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
