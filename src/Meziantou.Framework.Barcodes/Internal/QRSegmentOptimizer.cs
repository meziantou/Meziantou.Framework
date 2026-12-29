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
    private const int Unreachable = int.MaxValue / 2;

    private static ReadOnlySpan<EncodingMode> Modes => [EncodingMode.Numeric, EncodingMode.Alphanumeric, EncodingMode.Byte, EncodingMode.Kanji];

    public static (QRSegment[] Segments, int Version) Optimize(string data, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion, int headerBitCount, bool allowSegments, bool allowKanji)
    {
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
                if (IsLongerThan(data, (QRCodeVersion.GetDataCodewords(lastVersion, ecLevel) * 8) - headerBitCount, ref minimumBitCount))
                {
                    version = lastVersion;
                    continue;
                }

                segments = ChooseSegments(data, QRCodeType.Standard, version, allowSegments, allowKanji, out bitCount);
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
    /// <param name="type">The type of symbol.</param>
    /// <param name="version">The version of the symbol, which sets the sizes of the character count indicators.</param>
    /// <param name="allowSegments"><see langword="false"/> to encode the whole text in a single mode.</param>
    /// <param name="allowKanji"><see langword="false"/> to never use Kanji mode.</param>
    /// <param name="bitCount">The number of bits of the segments, or -1 when a count does not fit in its indicator.</param>
    /// <returns>The segments, or <see langword="null"/> when the version cannot encode a character of the text.</returns>
    public static QRSegment[]? ChooseSegments(string data, QRCodeType type, int version, bool allowSegments, bool allowKanji, out int bitCount)
    {
        var singleMode = DataAnalyzer.DetermineMode(data, allowKanji);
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
    /// <remarks>
    /// Let H be the size of the smallest indicators. A run of characters that another mode encodes in fewer bits saves at most
    /// S bits, and a segment of such a mode is in a single run. A segmentation with k of these segments and at least another
    /// one takes at least (k + 1) * H - k * S bits more than the data in the mode of the whole text, which is at least the
    /// indicators of that mode when S is at most 2 * H minus these indicators.
    /// </remarks>
    private static bool IsSingleModeOptimal(string data, EncodingMode singleMode, QRCodeType type, int version, bool allowKanji)
    {
        var minimumHeaderBits = int.MaxValue;
        foreach (var mode in Modes)
        {
            var countBits = QRSymbolFormat.GetCharacterCountBits(type, version, mode);
            if (countBits >= 0 && (mode is not EncodingMode.Kanji || allowKanji))
            {
                minimumHeaderBits = Math.Min(minimumHeaderBits, countBits);
            }
        }

        // In sixths of a bit, as in ComputeSegments
        var modeIndicatorBits = QRSymbolFormat.GetModeIndicatorBits(type, version);
        var maximumSaving = 6 * ((2 * (modeIndicatorBits + minimumHeaderBits)) - modeIndicatorBits - QRSymbolFormat.GetCharacterCountBits(type, version, singleMode));
        if (maximumSaving < 0)
            return false;

        // No mode encodes a digit, or a Kanji character, in fewer bits
        if (singleMode is EncodingMode.Numeric or EncodingMode.Kanji)
            return true;

        var saving = 0;
        foreach (var c in data)
        {
            var characterSaving = singleMode is EncodingMode.Alphanumeric
                ? (char.IsAsciiDigit(c) ? 33 - 20 : 0)
                : c switch
                {
                    _ when char.IsAsciiDigit(c) => 48 - 20,
                    _ when char.IsAscii(c) => DataAnalyzer.IsAlphanumeric(c) ? 48 - 33 : 0,
                    _ => allowKanji && DataAnalyzer.IsKanji(c) ? (GetUtf8ByteCount(c, length: 1) * 48) - 78 : 0,
                };

            saving = characterSaving is 0 ? 0 : saving + characterSaving;
            if (saving > maximumSaving)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Gets whether every segmentation of the text, whatever the symbol, takes more than a number of bits.
    /// </summary>
    /// <param name="minimumBitCount">The result of <see cref="GetMinimumBitCount"/> for the text, or -1 when not computed yet.</param>
    public static bool IsLongerThan(string data, int bitCount, ref int minimumBitCount)
    {
        // A code unit takes at most 24 bits (a character of 3 bytes in UTF-8), so a text short enough is never longer
        if ((long)data.Length * 24 <= bitCount)
            return false;

        if (minimumBitCount < 0)
        {
            minimumBitCount = GetMinimumBitCount(data);
        }

        return minimumBitCount > bitCount;
    }

    /// <summary>
    /// Gets a number of bits that no segmentation of the text goes below, whatever the symbol: each code point costs at
    /// least the bits of its cheapest mode, and the segments also have a header.
    /// </summary>
    public static int GetMinimumBitCount(string data)
    {
        // In sixths of a bit, as in ComputeSegments
        var cost = 0L;
        var index = 0;
        while (index < data.Length)
        {
            var c = data[index];
            var length = char.IsHighSurrogate(c) && index + 1 < data.Length && char.IsLowSurrogate(data[index + 1]) ? 2 : 1;
            cost += c switch
            {
                _ when char.IsAsciiDigit(c) => 20,
                _ when DataAnalyzer.IsAlphanumeric(c) => 33,
                _ when length is 1 && DataAnalyzer.IsKanji(c) => 78,
                _ => GetUtf8ByteCount(c, length) * 48,
            };
            index += length;
        }

        return (int)Math.Min(int.MaxValue, (cost + 5) / 6);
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

        // charModes[unit * ModeCount + state] is the mode of the code point when the state after it is 'state', or -1
        var unitStarts = new int[data.Length];
        var charModes = new sbyte[data.Length * ModeCount];
        var unitCount = 0;
        Span<int> previousCosts = stackalloc int[ModeCount];
        Span<int> stayCosts = stackalloc int[ModeCount];
        headerCosts.CopyTo(previousCosts);

        var index = 0;
        while (index < data.Length)
        {
            var c = data[index];
            var length = char.IsHighSurrogate(c) && index + 1 < data.Length && char.IsLowSurrogate(data[index + 1]) ? 2 : 1;

            // The cost of continuing the segment of each mode with the code point, or Unreachable when the mode cannot
            // encode it
            stayCosts[0] = previousCosts[0] < Unreachable && char.IsAsciiDigit(c) ? previousCosts[0] + 20 : Unreachable;
            stayCosts[1] = previousCosts[1] < Unreachable && (DataAnalyzer.IsAlphanumeric(c) || (hasFnc1 && c is QRFnc1.Separator)) ? previousCosts[1] + (hasFnc1 && c is '%' ? 66 : 33) : Unreachable;
            stayCosts[2] = previousCosts[2] < Unreachable ? previousCosts[2] + (GetUtf8ByteCount(c, length) * 48) : Unreachable;
            stayCosts[3] = previousCosts[3] < Unreachable && length is 1 && DataAnalyzer.IsKanji(c) ? previousCosts[3] + 78 : Unreachable;

            // Ending the segment after this code point rounds its cost up to a whole bit. The cheapest segment to end
            // before a segment of another mode is the cheapest one, or the second cheapest for the mode of the cheapest
            // one; the lowest mode wins a tie.
            var best = -1;
            var bestCost = Unreachable;
            var second = -1;
            var secondCost = Unreachable;
            for (var from = 0; from < ModeCount; from++)
            {
                if (stayCosts[from] >= Unreachable)
                    continue;

                var cost = (stayCosts[from] + 5) / 6 * 6;
                if (cost < bestCost)
                {
                    second = best;
                    secondCost = bestCost;
                    best = from;
                    bestCost = cost;
                }
                else if (cost < secondCost)
                {
                    second = from;
                    secondCost = cost;
                }
            }

            // No mode of the symbol encodes the character
            if (best < 0)
                return null;

            // Start a new segment after this code point to switch to another mode, when it costs less than staying
            var modes = charModes.AsSpan(unitCount * ModeCount, ModeCount);
            for (var to = 0; to < ModeCount; to++)
            {
                var cost = stayCosts[to];
                var mode = cost < Unreachable ? (sbyte)to : (sbyte)-1;
                var (from, fromCost) = best != to ? (best, bestCost) : (second, secondCost);
                if (headerCosts[to] < Unreachable && from >= 0 && fromCost + headerCosts[to] < cost)
                {
                    cost = fromCost + headerCosts[to];
                    mode = (sbyte)from;
                }

                previousCosts[to] = cost;
                modes[to] = mode;
            }

            unitStarts[unitCount] = index;
            unitCount++;
            index += length;
        }

        var state = 0;
        for (var mode = 1; mode < ModeCount; mode++)
        {
            if (previousCosts[mode] < previousCosts[state])
            {
                state = mode;
            }
        }

        // Walk back from the last code point, and merge the code points of the same mode
        var segments = new List<QRSegment>();
        var end = data.Length;
        var segmentMode = -1;
        for (var unit = unitCount - 1; unit >= 0; unit--)
        {
            var mode = charModes[(unit * ModeCount) + state];
            if (mode != segmentMode)
            {
                if (segmentMode >= 0)
                {
                    segments.Add(new QRSegment(Modes[segmentMode], unitStarts[unit + 1], end - unitStarts[unit + 1]));
                    end = unitStarts[unit + 1];
                }

                segmentMode = mode;
            }

            state = mode;
        }

        segments.Add(new QRSegment(Modes[segmentMode], 0, end));
        segments.Reverse();
        return [.. segments];
    }
}
