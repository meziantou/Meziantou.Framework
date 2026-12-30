using System.Buffers;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Splits a text into segments of different encoding modes, with the modes and the indicator sizes of a standard QR, Micro
/// QR or rMQR version, and chooses the smallest standard QR version that holds them.
/// </summary>
/// <remarks>
/// The size of the character count indicators of standard QR codes changes at versions 10 and 27, so the best
/// segmentation is computed once per range of versions. Whenever the whole text in a single mode takes no more bits than the best segmentation found,
/// or when segments are not allowed, the single mode is used, so the symbols of homogeneous texts do not change.
/// </remarks>
internal static class QRSegmentOptimizer
{
    private const int ModeCount = 4;
    private const int NumericState = 0;
    private const int AlphanumericState = 1;
    private const int ByteState = 2;
    private const int KanjiState = 3;
    private const int Unreachable = int.MaxValue / 2;

    // The costs of a character in sixths of a bit, so that they are integers. A character of the byte mode has 1 to 4 bytes.
    private const int DigitCost = 20;
    private const int AlphanumericCost = 33;
    private const int ByteCost = 48;
    private const int KanjiCost = 78;

    // For each ASCII character, the bits that its cheapest mode saves over the byte mode
    private static readonly byte[] AsciiByteSavings = CreateAsciiByteSavings();

    private static ReadOnlySpan<EncodingMode> Modes => [EncodingMode.Numeric, EncodingMode.Alphanumeric, EncodingMode.Byte, EncodingMode.Kanji];

    private static byte[] CreateAsciiByteSavings()
    {
        var result = new byte[128];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (char)i switch
            {
                >= '0' and <= '9' => ByteCost - DigitCost,
                var c when DataAnalyzer.IsAlphanumeric(c) => ByteCost - AlphanumericCost,
                _ => 0,
            };
        }

        return result;
    }

    public static (QRSegment[] Segments, int Version) Optimize(string data, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion, int? eciAssignmentNumber)
    {
        // With an ECI designator, the encoding of the bytes is explicit: readers do not guess it, and Kanji mode is not used
        var allowKanji = eciAssignmentNumber is null;
        var singleMode = DataAnalyzer.DetermineMode(data, allowKanji);
        var allowSegments = eciAssignmentNumber is not null || DataAnalyzer.CanSegmentWithoutEci(data, singleMode);
        var headerBitCount = eciAssignmentNumber is { } number ? DataEncoder.GetEciBitCount(number) : 0;
        QRSegment[]? segments = null;
        var bitCount = -1;
        var lastGroupVersion = 0;
        var minimumBitCount = -1;
        for (var version = minVersion; version <= maxVersion; version++)
        {
            var groupVersion = version switch
            {
                <= 9 => 9,
                <= 26 => 26,
                _ => 40,
            };

            if (groupVersion != lastGroupVersion)
            {
                lastGroupVersion = groupVersion;

                // The capacity grows with the version: when the largest version of the range cannot hold the data, no
                // version of the range can
                var lastVersion = Math.Min(groupVersion, maxVersion);
                if (IsLongerThan(data, singleMode, (QRCodeVersion.GetDataCodewords(lastVersion, ecLevel) * 8) - headerBitCount, ref minimumBitCount))
                {
                    version = lastVersion;
                    continue;
                }

                segments = ChooseSegments(data, singleMode, QRCodeType.Standard, version, allowSegments, allowKanji, out bitCount);
            }

            if (bitCount >= 0 && headerBitCount + bitCount <= QRCodeVersion.GetDataCodewords(version, ecLevel) * 8)
            {
                return (segments!, version);
            }
        }

        throw DataAnalyzer.CreateDataTooLongException(minVersion, maxVersion);
    }

    /// <summary>
    /// Gets the segments of the smallest GS1 QR code that holds element strings, after their FNC1 mode indicator, and its
    /// version. The FNC1 separators are GS characters.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data does not fit in the largest version.</exception>
    public static (QRCodeSegment[] Segments, int Version) OptimizeGs1(string data, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion)
    {
        QRCodeSegment[]? segments = null;
        var bitCount = -1;
        for (var version = minVersion; version <= maxVersion; version++)
        {
            // The sizes of the character count indicators change after the versions 9 and 26
            if (segments is null || version is 10 or 27)
            {
                var optimized = ComputeSegments(data, QRCodeType.Standard, version, allowKanji: false, hasFnc1: true)!;
                segments = [QRCodeSegment.Fnc1First, .. optimized.Select(segment => ToGs1Segment(data.Substring(segment.Start, segment.Length), segment.Mode))];
                bitCount = QRSymbolFormat.GetBitCount(segments, QRCodeType.Standard, version);
            }

            if (bitCount >= 0 && bitCount <= QRCodeVersion.GetDataCodewords(version, ecLevel) * 8)
                return (segments, version);
        }

        throw DataAnalyzer.CreateDataTooLongException(minVersion, maxVersion);

        static QRCodeSegment ToGs1Segment(string text, EncodingMode mode) => QRCodeSegment.FromValidatedText(mode, mode is EncodingMode.Alphanumeric ? QRFnc1.Escape(text) : text);
    }

    /// <summary>Gets the segments of the text, ready to encode.</summary>
    public static QRCodeSegment[] ToSegments(string data, QRSegment[] segments)
    {
        var result = new QRCodeSegment[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            result[i] = QRCodeSegment.FromValidatedText(segments[i].Mode, data.Substring(segments[i].Start, segments[i].Length));
        }

        return result;
    }

    /// <summary>
    /// Gets the number of bits of the segments with their mode and character count indicators, or -1 when the symbol
    /// does not support a mode or a count does not fit in its indicator.
    /// </summary>
    public static int GetBitCount(string data, QRSegment[] segments, QRCodeType type, int version)
    {
        if (type is QRCodeType.MicroQR && version is 1 && segments.Length is not 1)
            return -1;

        var bitCount = 0;
        foreach (var segment in segments)
        {
            var countBits = QRSymbolFormat.GetCharacterCountBits(type, version, segment.Mode);
            if (countBits < 0 || segment.GetCharacterCount(data) >= (1 << countBits))
                return -1;

            bitCount += QRSymbolFormat.GetModeIndicatorBits(type, version) + countBits + segment.GetDataBitCount(data);
        }

        return bitCount;
    }

    /// <summary>
    /// Chooses the segments of a text in a symbol of the given type and version.
    /// </summary>
    /// <param name="data">The text.</param>
    /// <param name="singleMode">The mode that encodes the whole text (<see cref="DataAnalyzer.DetermineMode(string, bool)"/>).</param>
    /// <param name="type">The type of symbol.</param>
    /// <param name="version">The version of the symbol, which sets the sizes of the character count indicators.</param>
    /// <param name="allowSegments"><see langword="false"/> to encode the whole text in a single mode.</param>
    /// <param name="allowKanji"><see langword="false"/> to never use Kanji mode.</param>
    /// <param name="bitCount">The number of bits of the segments, or -1 when a count does not fit in its indicator.</param>
    /// <returns>The segments, or <see langword="null"/> when the version cannot encode a character of the text.</returns>
    public static QRSegment[]? ChooseSegments(string data, EncodingMode singleMode, QRCodeType type, int version, bool allowSegments, bool allowKanji, out int bitCount)
    {
        QRSegment[] single = [new QRSegment(singleMode, 0, data.Length)];
        var singleBitCount = QRSymbolFormat.GetCharacterCountBits(type, version, singleMode) < 0 ? -2 : GetBitCount(data, single, type, version);
        if (!allowSegments)
        {
            bitCount = singleBitCount;
            return singleBitCount is -2 ? null : single;
        }

        if (singleBitCount >= 0 && IsSingleModeOptimal(data, singleMode, type, version, allowKanji))
        {
            bitCount = singleBitCount;
            return single;
        }

        var optimized = ComputeSegments(data, type, version, allowKanji);
        if (optimized is null)
        {
            bitCount = -1;
            return null;
        }

        // The single mode, unless the symbol does not support it, whenever it takes no more bits than the segments
        var optimizedBitCount = GetBitCount(data, optimized, type, version);
        if (singleBitCount is not -2 && (optimized.Length is 1 || (singleBitCount >= 0 && (optimizedBitCount < 0 || singleBitCount <= optimizedBitCount))))
        {
            bitCount = singleBitCount;
            return single;
        }

        bitCount = optimizedBitCount;
        return optimized;
    }

    /// <summary>
    /// Gets whether no segmentation of the text takes fewer bits than the mode of the whole text, without looking for the best
    /// one: <see langword="false"/> means that there can be one.
    /// </summary>
    private static bool IsSingleModeOptimal(string data, EncodingMode singleMode, QRCodeType type, int version, bool allowKanji)
    {
        // The size of the smallest indicators of the other modes
        var modeIndicatorBits = QRSymbolFormat.GetModeIndicatorBits(type, version);
        var otherHeaderBits = int.MaxValue;
        foreach (var mode in Modes)
        {
            var countBits = QRSymbolFormat.GetCharacterCountBits(type, version, mode);
            if (countBits >= 0 && mode != singleMode && (mode is not EncodingMode.Kanji || allowKanji))
            {
                otherHeaderBits = Math.Min(otherHeaderBits, modeIndicatorBits + countBits);
            }
        }

        var singleHeaderBits = modeIndicatorBits + QRSymbolFormat.GetCharacterCountBits(type, version, singleMode);
        return singleMode is EncodingMode.Byte
            ? IsByteModeOptimal(data, singleHeaderBits, otherHeaderBits, allowKanji)
            : IsTextModeOptimal(data, singleMode, singleHeaderBits, Math.Min(singleHeaderBits, otherHeaderBits));
    }

    /// <remarks>
    /// Let H be the size of the smallest indicators. A run of characters that another mode encodes in fewer bits saves at most
    /// S bits, and a segment of such a mode is in a single run. A segmentation with k of these segments and at least another
    /// one takes at least (k + 1) * H - k * S bits more than the data in the mode of the whole text, which is at least the
    /// indicators of that mode when S is at most 2 * H minus these indicators.
    /// </remarks>
    private static bool IsTextModeOptimal(string data, EncodingMode singleMode, int singleHeaderBits, int minimumHeaderBits)
    {
        // In sixths of a bit, as in ComputeSegments
        var maximumSaving = 6 * ((2 * minimumHeaderBits) - singleHeaderBits);
        if (maximumSaving < 0)
            return false;

        // No mode encodes a digit, or a Kanji character, in fewer bits
        if (singleMode is EncodingMode.Numeric or EncodingMode.Kanji)
            return true;

        var saving = 0;
        foreach (var c in data)
        {
            saving = char.IsAsciiDigit(c) ? saving + AlphanumericCost - DigitCost : 0;
            if (saving > maximumSaving)
                return false;
        }

        return true;
    }

    /// <remarks>
    /// Only the byte mode encodes the characters that no other mode encodes in fewer bits: they split the other ones into runs.
    /// A segmentation that uses segments of other modes in k of the runs has at least the indicators of k of these segments,
    /// and of a byte segment between two runs, before the first one unless it starts the text, and after the last one unless
    /// it ends the text. The byte mode has the indicators of one byte segment. So no segmentation takes fewer bits when each
    /// run saves at most the indicators of the two modes, or of the other mode only for a run at an end of the text.
    /// </remarks>
    private static bool IsByteModeOptimal(string data, int byteHeaderBits, int otherHeaderBits, bool allowKanji)
    {
        // In sixths of a bit, as in ComputeSegments
        var maximumSaving = 6 * (otherHeaderBits + byteHeaderBits);
        var maximumSavingAtEnd = 6 * otherHeaderBits;
        var savings = AsciiByteSavings;
        var saving = 0;
        var isFirstRun = true;
        foreach (var c in data)
        {
            var characterSaving = c < savings.Length ? savings[c]
                : allowKanji && DataAnalyzer.IsKanji(c) ? (GetUtf8ByteCount(c, length: 1) * ByteCost) - KanjiCost
                : 0;
            if (characterSaving is 0)
            {
                if (isFirstRun && saving > maximumSavingAtEnd)
                    return false;

                isFirstRun = false;
                saving = 0;
                continue;
            }

            saving += characterSaving;
            if (saving > maximumSaving)
                return false;
        }

        return saving <= (isFirstRun ? maximumSavingAtEnd - (6 * byteHeaderBits) : maximumSavingAtEnd);
    }

    /// <summary>
    /// Gets whether every segmentation of the text, whatever the symbol, takes more than a number of bits.
    /// </summary>
    /// <param name="singleMode">The mode that encodes the whole text (<see cref="DataAnalyzer.DetermineMode(string, bool)"/>).</param>
    /// <param name="bitCount">The number of bits.</param>
    /// <param name="minimumBitCount">The result of <see cref="GetMinimumBitCount"/> for the text, or -1 when not computed yet.</param>
    public static bool IsLongerThan(string data, EncodingMode singleMode, int bitCount, ref int minimumBitCount)
    {
        // A code unit takes at most 24 bits (a character of 3 bytes in UTF-8), so a text short enough is never longer
        if ((long)data.Length * 24 <= bitCount)
            return false;

        if (minimumBitCount < 0)
        {
            minimumBitCount = GetMinimumBitCount(data, singleMode);
        }

        return minimumBitCount > bitCount;
    }

    /// <summary>
    /// Gets a number of bits that no segmentation of the text goes below, whatever the symbol: each code point costs at
    /// least the bits of its cheapest mode, and the segments also have a header.
    /// </summary>
    public static int GetMinimumBitCount(string data, EncodingMode singleMode)
    {
        // In sixths of a bit, as in ComputeSegments. No mode encodes a digit, or a Kanji character, in fewer bits than its own.
        var index = singleMode is EncodingMode.Numeric or EncodingMode.Kanji ? data.Length : 0;
        var cost = (long)index * (singleMode is EncodingMode.Numeric ? DigitCost : KanjiCost);
        var savings = AsciiByteSavings;
        while (index < data.Length)
        {
            var c = data[index];
            if (c < savings.Length)
            {
                cost += ByteCost - savings[c];
                index++;
                continue;
            }

            var length = GetCodePointLength(data, index);
            cost += length is 1 && DataAnalyzer.IsKanji(c) ? KanjiCost : GetUtf8ByteCount(c, length) * ByteCost;
            index += length;
        }

        return (int)Math.Min(int.MaxValue, (cost + 5) / 6);
    }

    private static int GetCodePointLength(string data, int index)
    {
        return char.IsHighSurrogate(data[index]) && index + 1 < data.Length && char.IsLowSurrogate(data[index + 1]) ? 2 : 1;
    }

    // The number of bytes of a code point in UTF-8: a lone surrogate is encoded as U+FFFD, in 3 bytes
    internal static int GetUtf8ByteCount(char c, int length) => length is 2 ? 4 : c switch
    {
        < '\u0080' => 1,
        < '\u0800' => 2,
        _ => 3,
    };

    /// <summary>
    /// Finds the segmentation with the fewest bits by dynamic programming over the code points.
    /// </summary>
    /// <remarks>
    /// The costs are in sixths of a bit, so that a digit (10 bits per 3) and an alphanumeric character (11 bits per 2)
    /// have an integral cost. The state after a code point is the mode the next code point continues in; switching to
    /// another mode pays its mode and character count indicators, after rounding the cost of the current segment up to a
    /// whole bit. This is the algorithm of Project Nayuki's QR Code generator.
    /// </remarks>
    /// <param name="hasFnc1">
    /// Whether a FNC1 mode indicator precedes the data: the alphanumeric mode then encodes a GS character, the FNC1 separator,
    /// as one character, and a <c>%</c> as two (see <see cref="QRFnc1"/>).
    /// </param>
    internal static QRSegment[]? ComputeSegments(string data, QRCodeType type, int version, bool allowKanji, bool hasFnc1 = false)
    {
        // The cost of starting a segment of each mode, or Unreachable when the symbol does not support the mode
        Span<int> headerCosts = stackalloc int[ModeCount];
        for (var mode = 0; mode < ModeCount; mode++)
        {
            var countBits = QRSymbolFormat.GetCharacterCountBits(type, version, Modes[mode]);
            headerCosts[mode] = countBits < 0 || (mode is 3 && !allowKanji) ? Unreachable : (QRSymbolFormat.GetModeIndicatorBits(type, version) + countBits) * 6;
        }

        // modes[i] has a byte for each state (Numeric in the lowest one): the mode of the code point that starts at i when the
        // state after it is this one
        uint[]? rented = null;
        var modes = data.Length <= 128 ? stackalloc uint[128] : (rented = ArrayPool<uint>.Shared.Rent(data.Length));
        var state = headerCosts[ByteState] < Unreachable ? ComputeStates(data, headerCosts, hasFnc1, modes) : ComputeStatesWithoutByteMode(data, headerCosts, hasFnc1, modes);
        var result = state < 0 ? null : GetSegments(data, modes, state);
        if (rented is not null)
        {
            ArrayPool<uint>.Shared.Return(rented);
        }

        return result;
    }

    private static QRSegment[] GetSegments(string data, ReadOnlySpan<uint> modes, int state)
    {
        // Walk back from the last code point, and merge the code points of the same mode
        var segments = new List<QRSegment>();
        var end = data.Length;
        var segmentMode = -1;
        for (var index = data.Length; index > 0;)
        {
            var start = index - 1;
            if (start > 0 && char.IsLowSurrogate(data[start]) && char.IsHighSurrogate(data[start - 1]))
            {
                start--;
            }

            var mode = (int)(modes[start] >> (8 * state)) & 0xFF;
            if (mode != segmentMode)
            {
                if (segmentMode >= 0)
                {
                    segments.Add(new QRSegment(Modes[segmentMode], index, end - index));
                    end = index;
                }

                segmentMode = mode;
            }

            state = mode;
            index = start;
        }

        segments.Add(new QRSegment(Modes[segmentMode], 0, end));
        segments.Reverse();
        return [.. segments];
    }

    /// <summary>Computes the best states for a symbol that has all the modes, or all but the Kanji mode, and returns the last one.</summary>
    private static int ComputeStates(string data, ReadOnlySpan<int> headerCosts, bool hasFnc1, Span<uint> modes)
    {
        var (numericHeader, alphanumericHeader, byteHeader, kanjiHeader) = (headerCosts[NumericState], headerCosts[AlphanumericState], headerCosts[ByteState], headerCosts[KanjiState]);

        // The cost of each state. The header of the Kanji mode can be Unreachable, and then so is the cost of the state.
        var (numericCost, alphanumericCost, byteCost, kanjiCost) = (numericHeader, alphanumericHeader, byteHeader, kanjiHeader);
        var savings = AsciiByteSavings;
        for (var index = 0; index < data.Length;)
        {
            var c = data[index];
            var length = 1;
            var encodedByteCost = ByteCost;
            var isKanji = false;
            var isDigit = false;
            var isAlphanumeric = false;
            if (c < savings.Length)
            {
                isDigit = savings[c] is ByteCost - DigitCost;
                isAlphanumeric = savings[c] is not 0 || (hasFnc1 && c is QRFnc1.Separator);
            }
            else
            {
                length = GetCodePointLength(data, index);
                encodedByteCost = GetUtf8ByteCount(c, length) * ByteCost;
                isKanji = kanjiHeader < Unreachable && length is 1 && DataAnalyzer.IsKanji(c);
            }

            // The segment can end after the code point, in each mode that encodes it
            byteCost += encodedByteCost;
            var byteEnd = GetEnd(byteCost, ByteState);
            uint numericMode, alphanumericMode, byteMode, kanjiMode;
            if (isDigit)
            {
                numericCost += DigitCost;
                alphanumericCost += AlphanumericCost;
                var numericEnd = GetEnd(numericCost, NumericState);
                var alphanumericEnd = GetEnd(alphanumericCost, AlphanumericState);
                var textEnd = Math.Min(numericEnd, alphanumericEnd);
                (numericCost, numericMode) = ContinueOrSwitch(numericCost, NumericState, Math.Min(alphanumericEnd, byteEnd), numericHeader);
                (alphanumericCost, alphanumericMode) = ContinueOrSwitch(alphanumericCost, AlphanumericState, Math.Min(numericEnd, byteEnd), alphanumericHeader);
                (byteCost, byteMode) = ContinueOrSwitch(byteCost, ByteState, textEnd, byteHeader);
                (kanjiCost, kanjiMode) = Switch(Math.Min(textEnd, byteEnd), kanjiHeader);
            }
            else if (isAlphanumeric)
            {
                alphanumericCost += hasFnc1 && c is '%' ? 2 * AlphanumericCost : AlphanumericCost;
                var alphanumericEnd = GetEnd(alphanumericCost, AlphanumericState);
                var end = Math.Min(alphanumericEnd, byteEnd);
                (numericCost, numericMode) = Switch(end, numericHeader);
                (alphanumericCost, alphanumericMode) = ContinueOrSwitch(alphanumericCost, AlphanumericState, byteEnd, alphanumericHeader);
                (byteCost, byteMode) = ContinueOrSwitch(byteCost, ByteState, alphanumericEnd, byteHeader);
                (kanjiCost, kanjiMode) = Switch(end, kanjiHeader);
            }
            else if (isKanji)
            {
                kanjiCost += KanjiCost;
                var kanjiEnd = GetEnd(kanjiCost, KanjiState);
                var end = Math.Min(kanjiEnd, byteEnd);
                (numericCost, numericMode) = Switch(end, numericHeader);
                (alphanumericCost, alphanumericMode) = Switch(end, alphanumericHeader);
                (byteCost, byteMode) = ContinueOrSwitch(byteCost, ByteState, kanjiEnd, byteHeader);
                (kanjiCost, kanjiMode) = ContinueOrSwitch(kanjiCost, KanjiState, byteEnd, kanjiHeader);
            }
            else
            {
                (numericCost, numericMode) = Switch(byteEnd, numericHeader);
                (alphanumericCost, alphanumericMode) = Switch(byteEnd, alphanumericHeader);
                byteMode = ByteState;
                (kanjiCost, kanjiMode) = Switch(byteEnd, kanjiHeader);
            }

            modes[index] = numericMode | (alphanumericMode << 8) | (byteMode << 16) | (kanjiMode << 24);
            index += length;
        }

        return GetBestState([numericCost, alphanumericCost, byteCost, kanjiCost]);
    }

    private static int GetBestState(ReadOnlySpan<int> costs)
    {
        var state = 0;
        for (var mode = 1; mode < costs.Length; mode++)
        {
            if (costs[mode] < costs[state])
            {
                state = mode;
            }
        }

        return state;
    }

    /// <summary>
    /// Computes the best states for the Micro QR codes M1 and M2, which have the numeric mode, and the alphanumeric mode in M2.
    /// Returns the last state, or -1 when no mode encodes a character.
    /// </summary>
    private static int ComputeStatesWithoutByteMode(string data, ReadOnlySpan<int> headerCosts, bool hasFnc1, Span<uint> modes)
    {
        var (numericHeader, alphanumericHeader) = (headerCosts[NumericState], headerCosts[AlphanumericState]);
        var (numericCost, alphanumericCost) = (numericHeader, alphanumericHeader);
        for (var index = 0; index < data.Length; index++)
        {
            var c = data[index];
            var isAlphanumeric = alphanumericHeader < Unreachable && (DataAnalyzer.IsAlphanumeric(c) || (hasFnc1 && c is QRFnc1.Separator));
            var isDigit = char.IsAsciiDigit(c);
            if (!isAlphanumeric && !isDigit)
                return -1;

            uint numericMode = NumericState;
            uint alphanumericMode = AlphanumericState;
            numericCost += DigitCost;
            if (isAlphanumeric)
            {
                alphanumericCost += hasFnc1 && c is '%' ? 2 * AlphanumericCost : AlphanumericCost;
                var numericEnd = GetEnd(numericCost, NumericState);
                var alphanumericEnd = GetEnd(alphanumericCost, AlphanumericState);
                if (isDigit)
                {
                    (numericCost, numericMode) = ContinueOrSwitch(numericCost, NumericState, alphanumericEnd, numericHeader);
                    (alphanumericCost, alphanumericMode) = ContinueOrSwitch(alphanumericCost, AlphanumericState, numericEnd, alphanumericHeader);
                }
                else
                {
                    (numericCost, numericMode) = Switch(alphanumericEnd, numericHeader);
                }
            }

            modes[index] = numericMode | (alphanumericMode << 8);
        }

        return alphanumericCost < numericCost ? AlphanumericState : NumericState;
    }

    /// <summary>
    /// Gets the end of a segment after a code point: its cost, rounded up to a whole bit, and the mode in the 2 lowest bits. The
    /// smallest end is the cheapest one, and the one of the lowest mode when the costs are equal.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetEnd(int cost, int state) => ((int)((uint)(cost + 5) / 6) * (6 * ModeCount)) | state;

    // Starts a segment of another mode after an end
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (int Cost, uint Mode) Switch(int end, int headerCost) => (Math.Min(Unreachable, (end / ModeCount) + headerCost), (uint)end % ModeCount);

    // Starts a segment of another mode after an end when it costs less than going on with the segment
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (int Cost, uint Mode) ContinueOrSwitch(int cost, int state, int end, int headerCost)
    {
        var switchCost = (end / ModeCount) + headerCost;
        return switchCost < cost ? (switchCost, (uint)end % ModeCount) : (cost, (uint)state);
    }
}
