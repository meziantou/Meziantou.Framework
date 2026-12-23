namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>
/// The decoders of the linear symbologies whose characters are wide and narrow elements (Code 39, Codabar, ITF) or
/// elements of 1 to 4 modules (Code 93, Code 128). Each one reads a symbol from its first dark run, left to right.
/// </summary>
internal static class LinearSymbolDecoders
{
    private static readonly PatternSet Code128Patterns = new([.. Code128Encoder.Patterns.Take(106).Select(RunPatterns.FromDigits)]);
    private static readonly PatternSet Code128Starts = new(Code128Patterns.Patterns[StartCodeA..(StartCodeC + 1)]);
    private static readonly int[] Code128Stop = RunPatterns.FromDigits(Code128Encoder.Patterns[106]);
    private static readonly PatternSet Code93Patterns = new([.. Code93Encoder.CharacterEncodings.Select(encoding => RunPatterns.FromModules(Convert.ToString(encoding, 2).PadLeft(9, '0')))]);
    private static readonly PatternSet Code93Start = new([Code93Patterns[Code93Asterisk]]);
    // The characters by the wide elements of their pattern, a bit each, the first element in the highest bit: '\0' when the
    // pattern is not a character
    private static readonly char[] Code39Characters = CreateCode39Characters();
    private static readonly char[] CodabarCharacters = CreateCodabarCharacters();

    // The ITF digits by the wide elements of their pattern, as Code39Characters; -1 when the pattern is not a digit
    private static readonly int[] ItfDigits = CreateItfDigits();
    private static readonly int Code39Start = Array.IndexOf(Code39Characters, '*');
    private static readonly int[] CodabarStarts = [Array.IndexOf(CodabarCharacters, 'A'), Array.IndexOf(CodabarCharacters, 'B'), Array.IndexOf(CodabarCharacters, 'C'), Array.IndexOf(CodabarCharacters, 'D')];

    // ISO/IEC 15417: 103 to 105 start in code set A, B or C, 106 is the stop character
    private const int StartCodeA = 103;
    private const int StartCodeC = 105;

    // The start and stop character of Code 93
    private const int Code93Asterisk = 47;

    // The values of the characters read by the Code 128 and Code 93 decoders: most positions read a few characters only,
    // and the list is reused by the next ones of the thread
    [ThreadStatic]
    private static List<int>? s_values;

    public static LinearMatch? TryDecodeCode128(ScanLine line, int start)
    {
        // Most runs start no symbol: the start characters are tested first
        if (!RunPatterns.IsAnyClose(line, start, Code128Starts, 11))
            return null;

        var first = RunPatterns.FindBest(line, start, Code128Patterns, 11);
        if (first is < StartCodeA or > StartCodeC)
            return null;

        var values = s_values ??= [];
        values.Clear();
        values.Add(first);
        var position = start + 6;
        while (true)
        {
            if (position + 7 > line.Count)
                return null;

            if (RunPatterns.Matches(line, position, Code128Stop))
                break;

            var value = RunPatterns.FindBest(line, position, Code128Patterns, 11);
            if (value < 0 || value >= StartCodeA)
                return null;

            values.Add(value);
            position += 6;
        }

        // The checksum is the start character plus each character times its position, modulo 103
        if (values.Count < 2)
            return null;

        // Reduced at each step: the weighted sum of a long symbol overflows an int
        var checksum = values[0] % 103;
        for (var i = 1; i < values.Count - 1; i++)
        {
            checksum = (checksum + (values[i] * (i % 103))) % 103;
        }

        if (checksum != values[^1])
            return null;

        var (text, isGs1) = DecodeCode128Text(values);
        if (text is null)
            return null;

        var end = position + 7;
        var moduleWidth = line.GetWidth(start, end - start) / ((11 * values.Count) + 13);
        if (isGs1)
        {
            // GS1-128: the human-readable interpretation of the element strings, or the element strings as they are when an
            // application identifier is not in the dictionary
            return new LinearMatch(BarcodeType.Gs1128, Gs1ElementStrings.FormatHumanReadable(text) ?? text, start, end, moduleWidth);
        }

        return new LinearMatch(BarcodeType.Code128, text, start, end, moduleWidth);
    }

    // The code sets A, B and C, the shift, FNC1 (a GS character, or GS1 data at the start) and FNC4 (extended ASCII)
    private static (string? Text, bool IsGs1) DecodeCode128Text(List<int> values)
    {
        var text = new StringBuilder();
        var codeSet = values[0] - StartCodeA; // 0: A, 1: B, 2: C
        var isGs1 = false;
        var shift = false;
        var fnc4 = false;
        var fnc4Latch = false;
        for (var i = 1; i < values.Count - 1; i++)
        {
            var value = values[i];
            var current = shift ? 1 - codeSet : codeSet;
            shift = false;
            if (value == 102)
            {
                if (i == 1)
                {
                    isGs1 = true;
                }
                else
                {
                    text.Append('\u001D');
                }

                continue;
            }

            if (current == 2)
            {
                switch (value)
                {
                    case < 100:
                        text.Append((char)('0' + (value / 10))).Append((char)('0' + (value % 10)));
                        break;
                    case 100:
                        codeSet = 1;
                        break;
                    case 101:
                        codeSet = 0;
                        break;
                    default:
                        return (null, false);
                }

                continue;
            }

            switch (value)
            {
                case < 96:
                    var c = current == 0 ? (value < 64 ? value + 32 : value - 64) : value + 32;
                    if (fnc4 != fnc4Latch)
                    {
                        c += 128;
                    }

                    fnc4 = false;
                    text.Append((char)c);
                    break;
                case 96 or 97:
                    // FNC3 and FNC2 are instructions to the reader
                    break;
                case 98:
                    shift = true;
                    break;
                case 99:
                    codeSet = 2;
                    break;
                case 100 or 101:
                    // In code set A, 101 is FNC4 and 100 switches to B; in code set B, 100 is FNC4 and 101 switches to A
                    if ((current == 0 && value == 101) || (current == 1 && value == 100))
                    {
                        // Two FNC4 in a row latch the extended ASCII
                        if (fnc4)
                        {
                            fnc4Latch = !fnc4Latch;
                            fnc4 = false;
                        }
                        else
                        {
                            fnc4 = true;
                        }
                    }
                    else
                    {
                        codeSet = value == 100 ? 1 : 0;
                    }

                    break;
            }
        }

        return (text.ToString(), isGs1);
    }

    public static LinearMatch? TryDecodeCode93(ScanLine line, int start)
    {
        if (!RunPatterns.IsAnyClose(line, start, Code93Start, 9) || RunPatterns.FindBest(line, start, Code93Patterns, 9) != Code93Asterisk)
            return null;

        var values = s_values ??= [];
        values.Clear();
        var position = start + 6;
        while (true)
        {
            var value = RunPatterns.FindBest(line, position, Code93Patterns, 9);
            if (value < 0)
                return null;

            position += 6;
            if (value == Code93Asterisk)
                break;

            values.Add(value);
        }

        // The stop character is followed by a termination bar of 1 module
        if (position >= line.Count || values.Count < 2)
            return null;

        var encoded = string.Concat(values.Select(value => Code93Encoder.Alphabet[value]));
        var data = encoded[..^2];
        if (Code93Encoder.Alphabet[Code93Encoder.ComputeChecksumIndex(data, 20)] != encoded[^2] || Code93Encoder.Alphabet[Code93Encoder.ComputeChecksumIndex(encoded[..^1], 15)] != encoded[^1])
            return null;

        var text = DecodeCode93Extended(data);
        if (text is null)
            return null;

        var end = position + 1;
        return new LinearMatch(BarcodeType.Code93, text, start, end, line.GetWidth(start, end - start) / ((9 * (values.Count + 2)) + 1));
    }

    // The full ASCII of Code 93: the shift characters a to d (written ($), (%), (/) and (+)) and the next character
    private static string? DecodeCode93Extended(string data)
    {
        var text = new StringBuilder(data.Length);
        for (var i = 0; i < data.Length; i++)
        {
            var c = data[i];
            if (c is not ('a' or 'b' or 'c' or 'd'))
            {
                text.Append(c);
                continue;
            }

            if (i + 1 >= data.Length || data[i + 1] is < 'A' or > 'Z')
                return null;

            var next = data[++i];
            var decoded = c switch
            {
                'a' => next - 'A' + 1,
                'b' => next switch
                {
                    <= 'E' => next - 'A' + 27,
                    <= 'J' => next - 'F' + ';',
                    <= 'O' => next - 'K' + '[',
                    <= 'T' => next - 'P' + '{',
                    'U' => 0,
                    'V' => '@',
                    'W' => '`',
                    _ => 127,
                },
                'c' => next switch
                {
                    <= 'O' => next - 'A' + '!',
                    'Z' => ':',
                    _ => -1,
                },
                _ => next - 'A' + 'a',
            };

            if (decoded < 0)
                return null;

            text.Append((char)decoded);
        }

        return text.ToString();
    }

    public static LinearMatch? TryDecodeCode39(ScanLine line, int start)
    {
        if (!IsCode39Start(line, start))
            return null;

        // The characters are read once to find the stop character, and again for the text: most starts read no symbol
        var position = start + 10;
        var length = 0;
        while (true)
        {
            var c = ReadCode39Character(line, position);
            if (c is null)
                return null;

            if (c == '*')
                break;

            length++;
            position += 10;
        }

        if (length is 0)
            return null;

        var end = position + 9;
        var text = string.Create(length, (line, start), static (text, state) =>
        {
            for (var i = 0; i < text.Length; i++)
            {
                text[i] = ReadCode39Character(state.line, state.start + (10 * (i + 1)))!.Value;
            }
        });

        // A character is 12 modules wide with wide elements of 2 modules, and is separated from the next one by a module
        var characters = length + 2;
        return new LinearMatch(BarcodeType.Code39, text, start, end, line.GetWidth(start, end - start) / ((13 * characters) - 1));
    }

    /// <summary>Gets whether the runs are the start character of Code 39, <c>*</c>: <see cref="IsWidePattern"/> of its pattern.</summary>
    private static bool IsCode39Start(ScanLine line, int start)
    {
        return start + 8 < line.Count && IsWidePattern(line.Runs.Slice(start, 9), Code39Start);
    }

    /// <summary>
    /// Gets whether the elements are classified as a pattern of wide elements (a bit each, the first element in the highest
    /// bit), as <see cref="TryClassify"/> does for its number of wide elements, without sorting the widths: its wide
    /// elements are the widest ones exactly when the narrowest of them is at least 1.2 times the widest of the others, which
    /// is positive, and the threshold between them then classifies each element as the pattern does.
    /// </summary>
    // IsWidePattern of the 4 start characters: the extremes of their wide and narrow elements, without testing the bits
    private static bool IsAnyCodabarStart(ReadOnlySpan<double> widths)
    {
        // An element is wide in every start character, and another is narrow in each: the narrowest wide element and the
        // widest narrow one of each character are bounded by them, most starts fail this test
        if (!(widths[CodabarStartWideElement] >= widths[CodabarStartNarrowElement] * 1.2))
            return false;

        var elements = CodabarStartElements;
        for (var p = 0; p < 4; p++)
        {
            var e = elements.AsSpan(p * 7, 7);
            var narrowestWide = Math.Min(Math.Min(widths[e[0]], widths[e[1]]), widths[e[2]]);
            var widestNarrow = Math.Max(Math.Max(Math.Max(widths[e[3]], widths[e[4]]), widths[e[5]]), widths[e[6]]);
            if (widestNarrow > 0 && narrowestWide >= widestNarrow * 1.2)
                return true;
        }

        return false;
    }

    // For each start character, its 3 wide elements then its 4 narrow ones
    private static readonly int[] CodabarStartElements = CreateCodabarStartElements();
    private static readonly int CodabarStartWideElement = GetCodabarStartElement(wide: true);
    private static readonly int CodabarStartNarrowElement = GetCodabarStartElement(wide: false);

    private static int GetCodabarStartElement(bool wide)
    {
        for (var i = 0; i < 7; i++)
        {
            if (CodabarStarts.All(start => ((start & (1 << (6 - i))) is not 0) == wide))
                return i;
        }

        throw new InvalidOperationException("The Codabar start characters have a common wide element and a common narrow element.");
    }

    private static int[] CreateCodabarStartElements()
    {
        var elements = new List<int>();
        foreach (var wide in CodabarStarts)
        {
            var wideElements = Enumerable.Range(0, 7).Where(i => (wide & (1 << (6 - i))) is not 0).ToArray();
            if (wideElements.Length is not 3)
                throw new InvalidOperationException("A Codabar start character has 3 wide elements.");

            elements.AddRange(wideElements);
            elements.AddRange(Enumerable.Range(0, 7).Where(i => (wide & (1 << (6 - i))) is 0));
        }

        return [.. elements];
    }

    private static bool IsWidePattern(ReadOnlySpan<double> widths, int wide)
    {
        var narrowestWide = double.MaxValue;
        var widestNarrow = double.MinValue;
        for (var i = 0; i < widths.Length; i++)
        {
            if ((wide & (1 << (widths.Length - 1 - i))) is not 0)
            {
                narrowestWide = Math.Min(narrowestWide, widths[i]);
            }
            else
            {
                widestNarrow = Math.Max(widestNarrow, widths[i]);
            }
        }

        return widestNarrow > 0 && narrowestWide >= widestNarrow * 1.2;
    }

    private static char? ReadCode39Character(ScanLine line, int start)
    {
        Span<double> widths = stackalloc double[9];
        Span<double> sorted = stackalloc double[9];
        if (!TryGetWidths(line, start, stride: 1, widths, sorted) || !TryClassify(widths, sorted, 3, out var wide))
            return null;

        var c = Code39Characters[wide];
        return c is '\0' ? null : c;
    }

    public static LinearMatch? TryDecodeCodabar(ScanLine line, int start)
    {
        // The start character is one of A, B, C or D: their patterns are tested first, without sorting the widths
        if (start + 6 >= line.Count)
            return null;

        var startWidths = line.Runs.Slice(start, 7);
        if (!IsAnyCodabarStart(startWidths))
            return null;

        var first = ReadCodabarCharacter(line, start);
        if (first is not ('A' or 'B' or 'C' or 'D'))
            return null;

        // The characters are read once to find the stop character, and again for the text: most starts read no symbol
        var length = 1;
        var position = start + 8;
        while (true)
        {
            var c = ReadCodabarCharacter(line, position);
            if (c is null)
                return null;

            length++;
            if (c is 'A' or 'B' or 'C' or 'D')
                break;

            position += 8;
        }

        if (length < 3)
            return null;

        var end = position + 7;
        var text = string.Create(length, (line, start), static (text, state) =>
        {
            for (var i = 0; i < text.Length; i++)
            {
                text[i] = ReadCodabarCharacter(state.line, state.start + (8 * i))!.Value;
            }
        });

        return new LinearMatch(BarcodeType.Codabar, text, start, end, GetNarrowWidth(line, start, end));
    }

    private static char? ReadCodabarCharacter(ScanLine line, int start)
    {
        // The characters have 2 or 3 wide elements of 7
        Span<double> widths = stackalloc double[7];
        Span<double> sorted = stackalloc double[7];
        if (!TryGetWidths(line, start, stride: 1, widths, sorted))
            return null;

        foreach (var wideCount in (ReadOnlySpan<int>)[2, 3])
        {
            if (TryClassify(widths, sorted, wideCount, out var wide) && CodabarCharacters[wide] is not '\0' and var c)
                return c;
        }

        return null;
    }

    public static LinearMatch? TryDecodeItf(ScanLine line, int start)
    {
        // The start pattern is 4 narrow elements, the stop pattern a wide bar and two narrow elements
        if (start + 4 > line.Count)
            return null;

        var narrow = GetItfNarrowWidth(line, start);
        for (var i = 0; i < 4; i++)
        {
            if (line.Runs[start + i] > narrow * 1.5)
                return null;
        }

        // The digits are read once to find the stop pattern, and again for the text: most starts read no symbol
        var position = start + 4;
        var length = 0;
        while (true)
        {
            if (position + 3 > line.Count)
                return null;

            if (IsItfStop(line, position, narrow))
                break;

            if (position + 10 > line.Count)
                return null;

            // The bars give the first digit, the spaces the second one
            if (ReadItfDigit(line, position) < 0 || ReadItfDigit(line, position + 1) < 0)
                return null;

            length += 2;
            position += 10;
        }

        if (length is 0)
            return null;

        var text = string.Create(length, (line, start), static (text, state) =>
        {
            for (var i = 0; i < text.Length; i++)
            {
                text[i] = (char)('0' + ReadItfDigit(state.line, state.start + 4 + (10 * (i / 2)) + (i % 2)));
            }
        });

        return new LinearMatch(BarcodeType.Itf, text, start, position + 3, narrow);
    }

    /// <summary>Gets the width of the narrow elements of the start pattern of ITF: the module width of its symbol.</summary>
    public static double GetItfNarrowWidth(ScanLine line, int start) => line.GetWidth(start, 4) / 4;

    // A digit of ITF: 5 elements of the same color, every other run from the start
    private static int ReadItfDigit(ScanLine line, int start)
    {
        Span<double> widths = stackalloc double[5];
        Span<double> sorted = stackalloc double[5];
        if (!TryGetWidths(line, start, stride: 2, widths, sorted) || !TryClassify(widths, sorted, 2, out var wide))
            return -1;

        return ItfDigits[wide];
    }

    private static bool IsItfStop(ScanLine line, int position, double narrow)
    {
        // A wide bar, a narrow space and a narrow bar, followed by the quiet zone (or the end of the line)
        return line.Runs[position] > narrow * 1.5
            && line.Runs[position + 1] < narrow * 1.5
            && line.Runs[position + 2] < narrow * 1.5
            && (position + 3 >= line.Count || line.Runs[position + 3] > narrow * 5);
    }

    /// <summary>Gets the widths of elements, every <paramref name="stride"/> runs from the start, and the same widths sorted.</summary>
    /// <returns><see langword="false"/> when the line ends before the last element.</returns>
    private static bool TryGetWidths(ScanLine line, int start, int stride, Span<double> widths, Span<double> sorted)
    {
        var count = widths.Length;
        if (start + ((count - 1) * stride) >= line.Count)
            return false;

        var runs = line.Runs;

        // An insertion sort: there are 9 elements at most, and this runs at every position of every line
        for (var i = 0; i < count; i++)
        {
            var width = runs[start + (i * stride)];
            widths[i] = width;
            var j = i;
            for (; j > 0 && sorted[j - 1] > width; j--)
            {
                sorted[j] = sorted[j - 1];
            }

            sorted[j] = width;
        }

        return true;
    }

    /// <summary>
    /// Classifies elements as wide or narrow: the <paramref name="wideCount"/> widest ones are wide when they are clearly
    /// wider. <paramref name="wide"/> has a bit per element, set when it is wide, the first element in the highest bit.
    /// </summary>
    private static bool TryClassify(ReadOnlySpan<double> widths, ReadOnlySpan<double> sorted, int wideCount, out int wide)
    {
        wide = 0;
        var count = widths.Length;
        var widestNarrow = sorted[count - wideCount - 1];
        var narrowestWide = sorted[count - wideCount];

        // The wide elements are 2 to 3 times as wide as the narrow ones: a smaller gap is noise
        if (widestNarrow <= 0 || narrowestWide < widestNarrow * 1.2)
            return false;

        var threshold = (widestNarrow + narrowestWide) / 2;
        foreach (var width in widths)
        {
            wide = (wide << 1) | (width > threshold ? 1 : 0);
        }

        return true;
    }

    private static char[] CreateCode39Characters()
    {
        var characters = new char[1 << 9];
        foreach (var (c, pattern) in Code39Encoder.CharacterPatterns)
        {
            var wide = 0;
            foreach (var element in pattern)
            {
                wide = (wide << 1) | (element is 'w' ? 1 : 0);
            }

            characters[wide] = c;
        }

        return characters;
    }

    private static char[] CreateCodabarCharacters()
    {
        var characters = new char[1 << 7];
        foreach (var (c, encoding) in CodabarEncoder.CharacterEncodings)
        {
            characters[encoding] = c;
        }

        return characters;
    }

    private static int[] CreateItfDigits()
    {
        var digits = new int[1 << 5];
        digits.AsSpan().Fill(-1);
        for (var digit = 0; digit < 10; digit++)
        {
            var wide = 0;
            foreach (var width in ItfEncoder.Patterns[digit])
            {
                wide = (wide << 1) | (width > 1 ? 1 : 0);
            }

            if (digits[wide] < 0)
            {
                digits[wide] = digit;
            }
        }

        return digits;
    }

    private static double GetNarrowWidth(ScanLine line, int start, int end)
    {
        var minimum = double.MaxValue;
        for (var i = start; i < end; i++)
        {
            minimum = Math.Min(minimum, line.Runs[i]);
        }

        return minimum;
    }
}
