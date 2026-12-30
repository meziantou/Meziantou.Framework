using System.Text;
using Meziantou.Framework.Barcodes.Internal;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Barcodes.Fuzz;

/// <summary>
/// The segments that the caller chooses must be encoded as they are, in the smallest version that holds them, and the
/// structured append sequences must split the data across at most 16 symbols of one version that give the data back in
/// order: the data codewords of each symbol are read back by <see cref="QRDataDecoder"/>, independently of the encoder.
/// </summary>
public static class QRSegmentFuzzTargets
{
    private static readonly Encoding ShiftJis = GetShiftJis();

    // A field is a selector byte (numeric, alphanumeric, UTF-8 text, raw bytes, Kanji, ECI) and its content, up to a NUL byte
    private static readonly (string Name, byte Selector)[] Selectors = [("N", 0), ("A", 1), ("B", 2), ("R", 3), ("K", 4), ("E", 5)];

    private static readonly string[][] SegmentSeeds =
    [
        ["A:HELLO ", "N:0123456789", "B:/item", "K:漢字"],
        ["E:26", "B:Café ", "N:20261110"],
        ["E:3", "R:é", "E:26", "B:€"],
        ["N:12345"],
        ["A:AB", "N:1234"],
        ["B:ab", "K:漢", "N:123456"],
        ["B:item ", "N:12345678901234567890", "A: OK"],
        ["A:PART LIST ", "N:" + new string('7', 120), "E:26", "B: end ✓"],
        ["N:" + new string('1', 41)],
        ["E:999999", "R:\u0001\u00FF"],
    ];

    private static readonly string[] StructuredAppendSeedTexts =
    [
        "HELLO", "Lorem ipsum dolor sit amet 0123456789 Lorem ipsum dolor sit amet 0123456789 Lorem ipsum dolor sit amet",
        "漢字のテスト 12345678901234567890 ABCDEF 漢字のテスト 漢字のテスト", "Café crème brûlée 😀 à la française, s'il vous plaît",
        "The quick brown fox jumps over the lazy dog. The quick brown fox jumps over the lazy dog.", new string('7', 400), "😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀",
    ];

    private static readonly string[] SegmentsTokens = ["\0\u0000", "\0\u0001", "\0\u0002", "\0\u0003", "\0\u0004", "\0\u0005", "0123456789", "ABC $%*+-./:", "abc", "漢字", "é", "€", "26", "3"];

    private static readonly string[] SegmentOptimizerTokens = ["\u001D", "%", "0123456789", "ABC $%*+-./:", "abc", "漢字", "é", "€", "😀"];

    private static readonly string[] StructuredAppendTokens = ["0123456789", "HELLO WORLD", "hello", "漢字", "é", "😀", "\uFEFF", " "];

    private static IEnumerable<(string Name, byte[] Data)> GetSegmentSeeds()
    {
        for (var type = 0; type < 3; type++)
        {
            for (var index = 0; index < SegmentSeeds.Length; index++)
            {
                yield return ($"segments-{type}-{index}", [(byte)type, (byte)(type is 2 ? 1 : 0), .. EncodeFields(SegmentSeeds[index])]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSegmentOptimizerSeeds()
    {
        string[] texts = ["HELLO 0123456789 world", "item 12345678901234567890 OK", "漢字のテスト 123 ABC", "Café 😀 2026", "A1B2C3D4", "https://example.com/PRODUCT/0123456789"];
        for (var index = 0; index < texts.Length; index++)
        {
            foreach (var (type, version) in new (byte, byte)[] { (0, 1), (0, 10), (0, 27), (1, 2), (1, 4), (2, 5), (2, 31) })
            {
                yield return FuzzSeed.FromText($"segment-optimizer-{index}-{type}-{version}", [type, version, (byte)(index % 2)], texts[index]);
            }
        }

        string[] gs1Texts = ["10ABC\u001D21XYZ", "10ABCDEFGH%\u001D21%%IJKLMN", "10a%b\u001D21123456789\u001D3103000123"];
        for (var index = 0; index < gs1Texts.Length; index++)
        {
            yield return FuzzSeed.FromText($"segment-optimizer-gs1-{index}", [0, 1, 2], gs1Texts[index]);
        }
    }

    // The segmentation of the text takes the fewest bits, which an exhaustive search over the segments finds, and no
    // segmentation goes below the minimum number of bits of the text
    [FuzzTarget("barcodes-qrcode-segment-optimizer")]
    [FuzzSeedSource(nameof(GetSegmentOptimizerSeeds))]
    [FuzzDictionary(nameof(SegmentOptimizerTokens))]
    internal static void SegmentOptimizerTarget(ReadOnlySpan<byte> data)
    {
        var type = (QRCodeType)(FuzzReader.ReadByte(ref data) % 3);
        var version = type switch
        {
            QRCodeType.MicroQR => 1 + (FuzzReader.ReadByte(ref data) % 4),
            QRCodeType.RMQR => 1 + (FuzzReader.ReadByte(ref data) % 32),
            _ => 1 + (FuzzReader.ReadByte(ref data) % 40),
        };
        var flags = FuzzReader.ReadByte(ref data);
        var allowKanji = (flags & 1) is not 0;
        var hasFnc1 = (flags & 2) is not 0;
        var text = FuzzText.Decode(data);
        if (text.Length is 0)
            return;

        // The search is quadratic in the number of code points
        if (text.Length > 80)
        {
            text = text[..80];
            if (char.IsHighSurrogate(text[^1]))
            {
                text = text[..^1];
            }
        }

        var segments = QRSegmentOptimizer.ComputeSegments(text, type, version, allowKanji, hasFnc1);
        var optimum = GetOptimalBitCount(text, type, version, allowKanji, hasFnc1);
        if (segments is null)
        {
            FuzzAssert.True(optimum is null, "A mode of the symbol encodes every code point, but no segmentation was found");
            return;
        }

        FuzzAssert.True(optimum is not null, "A segmentation was found, but a code point has no mode in the symbol");
        var end = 0;
        var bitCount = 0;
        foreach (var segment in segments)
        {
            FuzzAssert.Equal(end, segment.Start, "The segments follow each other");
            FuzzAssert.True(segment.Length > 0, "A segment is not empty");
            var cost = GetSegmentBitCount(text, segment.Start, segment.Start + segment.Length, segment.Mode, type, version, allowKanji, hasFnc1);
            FuzzAssert.True(cost is not null, "The mode of a segment encodes its characters");
            bitCount += cost.Value;
            end = segment.Start + segment.Length;
        }

        FuzzAssert.Equal(text.Length, end, "The segments cover the text");
        FuzzAssert.Equal(optimum.Value, bitCount, "The segmentation takes the fewest bits");
        if (!hasFnc1)
        {
            var chosen = QRSegmentOptimizer.ChooseSegments(text, DataAnalyzer.DetermineMode(text, allowKanji), type, version, allowSegments: true, allowKanji, out var chosenBitCount);
            FuzzAssert.True(chosen is not null, "The text has segments");
            FuzzAssert.Equal(QRSegmentOptimizer.GetBitCount(text, chosen, type, version), chosenBitCount, "The number of bits of the chosen segments");

            // The segmentation that takes the fewest bits may not fit in the character count indicators of a small symbol
            if (QRSegmentOptimizer.GetBitCount(text, segments, type, version) >= 0)
            {
                FuzzAssert.Equal(optimum.Value, chosenBitCount, "The chosen segments take the fewest bits");
            }
        }

        FuzzAssert.True(hasFnc1 || QRSegmentOptimizer.GetMinimumBitCount(text, DataAnalyzer.DetermineMode(text, allowKanji)) <= bitCount, "The minimum number of bits of the text is a lower bound");
    }

    private static int? GetOptimalBitCount(string text, QRCodeType type, int version, bool allowKanji, bool hasFnc1)
    {
        var starts = new List<int>();
        for (var index = 0; index < text.Length; index += char.IsSurrogatePair(text, index) ? 2 : 1)
        {
            starts.Add(index);
        }

        starts.Add(text.Length);

        // best[k] is the fewest bits of the first k code points
        var best = new int?[starts.Count];
        best[0] = 0;
        for (var j = 0; j < starts.Count - 1; j++)
        {
            if (best[j] is not { } prefix)
                continue;

            foreach (var mode in (ReadOnlySpan<EncodingMode>)[EncodingMode.Numeric, EncodingMode.Alphanumeric, EncodingMode.Byte, EncodingMode.Kanji])
            {
                for (var k = j + 1; k < starts.Count; k++)
                {
                    if (GetSegmentBitCount(text, starts[j], starts[k], mode, type, version, allowKanji, hasFnc1) is not { } cost)
                        break;

                    if (best[k] is null || prefix + cost < best[k])
                    {
                        best[k] = prefix + cost;
                    }
                }
            }
        }

        return best[^1];
    }

    // The bits of a segment of the text with its header, without the limit of the character count indicator, or null
    // when the mode cannot encode it in the symbol
    private static int? GetSegmentBitCount(string text, int start, int end, EncodingMode mode, QRCodeType type, int version, bool allowKanji, bool hasFnc1)
    {
        var countBits = QRSymbolFormat.GetCharacterCountBits(type, version, mode);
        if (countBits < 0 || (mode is EncodingMode.Kanji && !allowKanji))
            return null;

        var value = text[start..end];
        int dataBits;
        switch (mode)
        {
            case EncodingMode.Numeric when value.All(char.IsAsciiDigit):
                dataBits = ((10 * value.Length) + 2) / 3;
                break;

            case EncodingMode.Alphanumeric when !hasFnc1 && value.All(DataAnalyzer.IsAlphanumeric):
                dataBits = ((11 * value.Length) + 1) / 2;
                break;

            // After a FNC1 mode indicator, a separator is a % and a % is %%
            case EncodingMode.Alphanumeric when hasFnc1 && value.All(c => c is '\u001D' || DataAnalyzer.IsAlphanumeric(c)):
                dataBits = ((11 * (value.Length + value.Count(c => c is '%'))) + 1) / 2;
                break;

            case EncodingMode.Byte:
                dataBits = 8 * Encoding.UTF8.GetByteCount(value);
                break;

            case EncodingMode.Kanji when value.All(DataAnalyzer.IsKanji):
                dataBits = 13 * value.Length;
                break;

            default:
                return null;
        }

        return QRSymbolFormat.GetModeIndicatorBits(type, version) + countBits + dataBits;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStructuredAppendSeeds()
    {
        for (var index = 0; index < StructuredAppendSeedTexts.Length; index++)
        {
            foreach (var (level, maxVersion, flags) in new (byte, byte, byte)[] { (1, 39, 0), (0, 0, 0), (2, 1, 1), (3, 4, 2), (1, 2, 3) })
            {
                yield return FuzzSeed.FromText($"structured-append-{index}-{level}-{maxVersion}-{flags}", [level, maxVersion, flags], StructuredAppendSeedTexts[index]);
            }
        }

        for (var index = 0; index < SegmentSeeds.Length; index++)
        {
            yield return ($"structured-append-segments-{index}", [1, 0, 4, .. EncodeFields(SegmentSeeds[index])]);
        }
    }

    private static byte[] EncodeFields(string[] fields)
    {
        var result = new List<byte>();
        foreach (var field in fields)
        {
            if (result.Count > 0)
            {
                result.Add(0);
            }

            var selector = Selectors.First(item => field.StartsWith(item.Name + ":", StringComparison.Ordinal)).Selector;
            result.Add(selector);
            result.AddRange(selector is 3 ? Encoding.Latin1.GetBytes(field[2..]) : FuzzText.Encode(field[2..]));
        }

        return [.. result];
    }

    [FuzzTarget("barcodes-qrcode-segments")]
    [FuzzSeedSource(nameof(GetSegmentSeeds))]
    [FuzzDictionary(nameof(SegmentsTokens))]
    internal static void SegmentsTarget(byte typeByte, byte levelByte, ReadOnlySpan<byte> data)
    {
        var type = (QRCodeType)(typeByte % 3);
        var level = (ErrorCorrectionLevel)(levelByte % 4);
        if (!TryReadSegments(data, out var segments, out var expected))
            return;

        QRCode? Create()
        {
            try
            {
                return type switch
                {
                    QRCodeType.MicroQR => QRCode.CreateMicroQR(segments, level),
                    QRCodeType.RMQR => QRCode.CreateRMQR(segments, level),
                    _ => QRCode.Create(segments, level),
                };
            }
            catch (ArgumentException)
            {
                // No segment of data, an ECI designator in a Micro QR code, or an error correction level the type does not have
                return null;
            }
            catch (InvalidOperationException)
            {
                // Too long, or a mode the Micro QR versions do not have
                return null;
            }
        }

        var qr = Create();
        if (qr is null)
            return;

        FuzzAssert.Equal(type, qr.Type, "The QR code type");
        FuzzAssert.True(qr.StructuredAppend is null, "A single symbol is not part of a structured append sequence");
        BarcodesFuzzTargets.CheckSize(qr);
        BarcodesFuzzTargets.CheckFinderPattern(qr);
        BarcodesFuzzTargets.CheckFormatInformation(qr, level);
        var other = Create();
        FuzzAssert.True(other is not null && BarcodesFuzzTargets.SameModules(qr, other), "Encoding the same segments twice gives different symbols");

        // The decoder of the library gives the segments back, as the independent decoder of this project reads them
        var segmentsRead = QRCodeDecoder.Decode(qr).Segments;
        FuzzAssert.Equal(expected.Count, segmentsRead.Count, "The number of segments read by QRCodeDecoder");
        for (var i = 0; i < expected.Count; i++)
        {
            var segment = segmentsRead[i];
            FuzzAssert.Equal(expected[i].Mode, segment.Mode, "The mode of the segment read by QRCodeDecoder");
            FuzzAssert.Equal(expected[i].EciAssignmentNumber, segment.EciAssignmentNumber ?? 0, "The ECI assignment number read by QRCodeDecoder");
            var segmentData = segment.Mode switch
            {
                QRCodeSegmentMode.Byte => segment.Bytes.ToArray(),
                QRCodeSegmentMode.Kanji => ShiftJis.GetBytes(segment.Text!),
                QRCodeSegmentMode.Eci => [],
                _ => Encoding.ASCII.GetBytes(segment.Text!),
            };
            FuzzAssert.True(expected[i].Data.AsSpan().SequenceEqual(segmentData), "The data of the segment read by QRCodeDecoder");
        }

        if (type is not QRCodeType.Standard)
            return;

        // The segments are encoded as they are, in the smallest version that holds them
        var decoded = QRDataDecoder.Decode(DataEncoder.Encode(segments, qr.Version, level, structuredAppend: null), qr.Version);
        FuzzAssert.True(decoded.StructuredAppend is null, "A single symbol has a structured append header");
        FuzzAssert.Equal(expected.Count, decoded.Segments.Count, "The number of segments");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected[i].Mode, decoded.Segments[i].Mode, "The mode of the segment");
            FuzzAssert.Equal(expected[i].EciAssignmentNumber, decoded.Segments[i].EciAssignmentNumber, "The ECI assignment number");
            FuzzAssert.True(expected[i].Data.AsSpan().SequenceEqual(decoded.Segments[i].Data), "The data of the segment");
        }

        if (qr.Version > 1)
        {
            var bitCount = QRSymbolFormat.GetBitCount(segments, QRCodeType.Standard, qr.Version - 1);
            FuzzAssert.True(bitCount < 0 || bitCount > QRCodeVersion.GetDataCodewords(qr.Version - 1, level) * 8, "The segments fit in a smaller version");
        }
    }

    [FuzzTarget("barcodes-qrcode-structured-append")]
    [FuzzSeedSource(nameof(GetStructuredAppendSeeds))]
    [FuzzDictionary(nameof(StructuredAppendTokens))]
    internal static void StructuredAppendTarget(byte levelByte, byte maxVersionByte, byte flags, ReadOnlySpan<byte> data)
    {
        var level = (ErrorCorrectionLevel)(levelByte % 4);
        var maxVersion = 1 + (maxVersionByte % 40);
        var minVersion = 1 + ((flags >> 3) % maxVersion);
        var useEci = (flags & 1) is not 0;
        var kind = (flags >> 1) & 3;
        var options = new QRCodeOptions { MinimumVersion = minVersion, MaximumVersion = maxVersion };

        // The data units of the input, with the ECI designator in force for each of them
        List<(byte Value, int Eci)> expected;
        QRStructuredAppendPlan plan;
        Func<IReadOnlyList<QRCode>> create;
        string? text = null;
        IReadOnlyList<QRCodeSegment>? planSegments = null;
        try
        {
            switch (kind)
            {
                case 0 or 3:
                    text = FuzzText.Decode(data);
                    if (text.Length is 0)
                        return;

                    options.EciAssignmentNumber = useEci ? QRCodeOptions.Utf8EciAssignmentNumber : null;
                    expected = [];
                    plan = QRStructuredAppendEncoder.Plan(text, level, minVersion, maxVersion, options.EciAssignmentNumber);
                    var textCopy = text;
                    create = () => QRCode.CreateStructuredAppend(textCopy, level, options);
                    break;

                case 1:
                    if (data.IsEmpty)
                        return;

                    options.EciAssignmentNumber = useEci ? 3 : null;
                    var eci = useEci ? 3 : -1;
                    expected = [.. data.ToArray().Select(b => (b, eci))];
                    planSegments = useEci ? [QRCodeSegment.CreateEci(3), QRCodeSegment.CreateByte(data)] : [QRCodeSegment.CreateByte(data)];
                    plan = QRStructuredAppendEncoder.Plan(planSegments, level, minVersion, maxVersion);
                    var bytes = data.ToArray();
                    create = () => QRCode.CreateStructuredAppend(bytes, level, options);
                    break;

                default:
                    if (!TryReadSegments(data, out var segments, out var expectedSegments) || !segments.Any(segment => segment.Mode is not QRCodeSegmentMode.Eci))
                        return;

                    expected = Flatten(expectedSegments);
                    planSegments = segments;
                    plan = QRStructuredAppendEncoder.Plan(segments, level, minVersion, maxVersion);
                    create = () => QRCode.CreateStructuredAppend(segments, level, options);
                    break;
            }
        }
        catch (InvalidOperationException ex)
        {
            FuzzAssert.True(ex.Message.Contains("too long", StringComparison.Ordinal), "Unexpected exception: " + ex.Message);
            return;
        }

        FuzzAssert.True(plan.Parts.Length is >= 1 and <= 16, $"A sequence of {plan.Parts.Length} symbols");
        FuzzAssert.True(plan.Version >= minVersion && plan.Version <= maxVersion, $"Version {plan.Version} is not in {minVersion}-{maxVersion}");

        // The last version of a range of character count indicator sizes holds the most segments of its range: none needs
        // fewer symbols than the plan, nor as few with a smaller version
        foreach (var lastVersionOfRange in new[] { 9, 26 })
        {
            if (lastVersionOfRange < minVersion || lastVersionOfRange > maxVersion)
                continue;

            QRStructuredAppendPlan? other;
            try
            {
                other = text is not null
                    ? QRStructuredAppendEncoder.Plan(text, level, lastVersionOfRange, lastVersionOfRange, options.EciAssignmentNumber)
                    : QRStructuredAppendEncoder.Plan(planSegments!, level, lastVersionOfRange, lastVersionOfRange);
            }
            catch (InvalidOperationException)
            {
                other = null;
            }

            FuzzAssert.True(other is null || other.Parts.Length > plan.Parts.Length || (other.Parts.Length == plan.Parts.Length && plan.Version <= lastVersionOfRange), $"Version {lastVersionOfRange} needs {other?.Parts.Length} symbols, the plan {plan.Parts.Length} symbols of version {plan.Version}");
        }

        // Read back every symbol: its header, then its data
        var decodedText = new StringBuilder();
        var decodedUnits = new List<(byte Value, int Eci)>();
        for (var i = 0; i < plan.Parts.Length; i++)
        {
            var decoded = QRDataDecoder.Decode(DataEncoder.Encode(plan.Parts[i], plan.Version, level, new QRCodeStructuredAppend(i, plan.Parts.Length, plan.Parity)), plan.Version);
            FuzzAssert.Equal(((int, int, int)?)(i, plan.Parts.Length, plan.Parity), decoded.StructuredAppend, "The structured append header");
            FuzzAssert.True(decoded.Segments.Any(segment => segment.Mode is not QRCodeSegmentMode.Eci), "A symbol without data");
            if (useEci && kind is not 2)
            {
                FuzzAssert.Equal(QRCodeSegmentMode.Eci, decoded.Segments[0].Mode, "Every symbol starts with the ECI designator");
            }

            var eci = -1;
            foreach (var segment in decoded.Segments)
            {
                if (segment.Mode is QRCodeSegmentMode.Eci)
                {
                    eci = segment.EciAssignmentNumber;
                    continue;
                }

                decodedUnits.AddRange(segment.Data.Select(b => (b, eci)));
                if (text is not null)
                {
                    FuzzAssert.False(useEci && segment.Mode is QRCodeSegmentMode.Kanji, "A text with an ECI designator has a Kanji segment");
                    decodedText.Append(segment.Mode switch
                    {
                        QRCodeSegmentMode.Kanji => ShiftJis.GetString(segment.Data),
                        QRCodeSegmentMode.Byte => DecodeUtf8(segment.Data),
                        _ => Encoding.ASCII.GetString(segment.Data),
                    });
                }
            }
        }

        if (text is not null)
        {
            FuzzAssert.Equal(BarcodesFuzzTargets.ReplaceLoneSurrogates(text), decodedText.ToString(), "The text of the sequence");
        }
        else
        {
            FuzzAssert.Equal(expected.Count, decodedUnits.Count, "The number of bytes of the sequence");
            for (var i = 0; i < expected.Count; i++)
            {
                FuzzAssert.Equal(expected[i], decodedUnits[i], $"The byte {i} of the sequence and its ECI designator");
            }
        }

        var parity = 0;
        foreach (var (value, _) in decodedUnits)
        {
            parity ^= value;
        }

        FuzzAssert.Equal(parity, (int)plan.Parity, "The parity is the XOR of the bytes of the data");

        // The public API gives the symbols of the plan
        var symbols = create();
        FuzzAssert.Equal(plan.Parts.Length, symbols.Count, "The number of symbols");
        for (var i = 0; i < symbols.Count; i++)
        {
            var symbol = symbols[i];
            FuzzAssert.Equal((QRCodeType.Standard, plan.Version, level), (symbol.Type, symbol.Version, symbol.ErrorCorrectionLevel), "The symbol of the sequence");
            FuzzAssert.Equal((i, symbols.Count, plan.Parity), (symbol.StructuredAppend!.Index, symbol.StructuredAppend.Count, symbol.StructuredAppend.Parity), "The place of the symbol in the sequence");
            BarcodesFuzzTargets.CheckSize(symbol);
            BarcodesFuzzTargets.CheckFinderPattern(symbol);
            BarcodesFuzzTargets.CheckFormatInformation(symbol, level);
        }

        // The decoder of the library reads the symbols back and puts the sequence together, in any order
        var merged = QRCodeDecoder.MergeStructuredAppend(symbols.Select(QRCodeDecoder.Decode).Reverse());
        if (text is not null)
        {
            FuzzAssert.Equal(BarcodesFuzzTargets.ReplaceLoneSurrogates(text), merged, "The text of the sequence read by QRCodeDecoder");
        }
        else if (kind is 1)
        {
            var bytes = expected.Select(unit => unit.Value).ToArray();
            // Without ECI designator, the decoder guesses the character set: UTF-8, Shift JIS (bytes 0x80 to 0x9F, katakana) or ISO/IEC 8859-1
            var expectedText = useEci ? Encoding.Latin1.GetString(bytes) : EciCharacterSets.GetString(bytes, assignmentNumber: null);
            FuzzAssert.Equal(expectedText, merged, "The text of the sequence read by QRCodeDecoder");
        }
    }

    // Each symbol holds whole characters: its UTF-8 bytes decode alone
    private static string DecodeUtf8(byte[] data)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(data);
        }
        catch (DecoderFallbackException)
        {
            FuzzAssert.Fail("A symbol ends in the middle of a character");
            throw;
        }
    }

    private static List<(byte Value, int Eci)> Flatten(List<QRDecodedSegment> segments)
    {
        var result = new List<(byte, int)>();
        var eci = -1;
        foreach (var segment in segments)
        {
            if (segment.Mode is QRCodeSegmentMode.Eci)
            {
                eci = segment.EciAssignmentNumber;
            }
            else
            {
                result.AddRange(segment.Data.Select(b => (b, eci)));
            }
        }

        return result;
    }

    /// <summary>Reads the segments of the input, and the data that a reader gets back from each of them.</summary>
    private static bool TryReadSegments(ReadOnlySpan<byte> data, out List<QRCodeSegment> segments, out List<QRDecodedSegment> expected)
    {
        segments = [];
        expected = [];
        while (!data.IsEmpty)
        {
            var field = FuzzReader.ReadUntil(ref data, 0);
            if (field.IsEmpty)
                continue;

            var selector = field[0] % Selectors.Length;
            var content = field[1..];
            var text = FuzzText.Decode(content);
            try
            {
                switch (selector)
                {
                    case 0:
                        segments.Add(QRCodeSegment.CreateNumeric(text));
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Numeric, Encoding.ASCII.GetBytes(text), 0));
                        break;
                    case 1:
                        segments.Add(QRCodeSegment.CreateAlphanumeric(text));
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Alphanumeric, Encoding.ASCII.GetBytes(text), 0));
                        break;
                    case 2:
                        segments.Add(QRCodeSegment.CreateByte(text));
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Byte, Encoding.UTF8.GetBytes(text), 0));
                        break;
                    case 3:
                        segments.Add(QRCodeSegment.CreateByte(content));
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Byte, content.ToArray(), 0));
                        break;
                    case 4:
                        segments.Add(QRCodeSegment.CreateKanji(text));

                        // Kanji mode encodes the characters that decode to themselves
                        var shiftJis = ShiftJis.GetBytes(text);
                        FuzzAssert.Equal(text, ShiftJis.GetString(shiftJis), "A character of a Kanji segment does not decode to itself");
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Kanji, shiftJis, 0));
                        break;
                    default:
                        // Up to 6 decimal digits, any byte standing for a digit
                        var number = 0;
                        foreach (var b in content[..Math.Min(content.Length, 6)])
                        {
                            number = (number * 10) + ((b - '0' + 250) % 10);
                        }

                        segments.Add(QRCodeSegment.CreateEci(number));
                        expected.Add(new QRDecodedSegment(QRCodeSegmentMode.Eci, [], number));
                        break;
                }
            }
            catch (ArgumentException)
            {
                // Empty, or a character that the mode cannot encode
                return false;
            }
        }

        return segments.Count > 0;
    }

    private static Encoding GetShiftJis()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding("shift_jis", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}
