using System.Globalization;
using System.Numerics;

namespace Meziantou.Framework.Barcodes.Internal.MicroQR;

internal static class MicroQREncoder
{
    private const int MaskCount = 4;

    // The number of codewords of the largest version
    private const int MaximumCodewords = 24;

    // The data modules that each mask of each version (from 1) flips, created on first use
    private static readonly ulong[]?[] Masks = new ulong[]?[5 * MaskCount];

    public static QRCode Encode(string data, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion)
    {
        var singleMode = DataAnalyzer.DetermineMode(data, allowKanji: true);
        var allowSegments = DataAnalyzer.CanSegmentWithoutEci(data, singleMode);
        var isEncodable = false;
        for (var version = minVersion; version <= maxVersion; version++)
        {
            if (!MicroQRVersion.IsECLevelSupported(version, ecLevel))
                continue;

            var segments = QRSegmentOptimizer.ChooseSegments(data, singleMode, QRCodeType.MicroQR, version, allowSegments, allowKanji: true, out var bitCount);
            if (segments is null)
                continue;

            isEncodable = true;
            var effectiveECLevel = MicroQRVersion.ResolveECLevel(version, ecLevel);
            if (bitCount >= 0 && bitCount <= MicroQRVersion.GetDataBitCapacity(version, effectiveECLevel))
            {
                var buffer = new BitBuffer();
                foreach (var segment in segments)
                {
                    DataEncoderHelper.WriteSegment(buffer, data.AsSpan(segment.Start, segment.Length), segment.Mode, QRCodeType.MicroQR, version);
                }

                return Build(buffer, version, effectiveECLevel);
            }
        }

        throw CreateException(isEncodable, ecLevel, minVersion, maxVersion, "The data has characters that a Micro QR code of version {0} cannot encode with the error correction level {1}: M1 encodes digits, M2 digits and uppercase alphanumeric characters.");
    }

    public static QRCode Encode(IReadOnlyList<QRCodeSegment> segments, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion)
    {
        var isEncodable = false;
        for (var version = minVersion; version <= maxVersion; version++)
        {
            if (!MicroQRVersion.IsECLevelSupported(version, ecLevel) || (version is 1 && segments.Count is not 1) || !segments.All(segment => QRSymbolFormat.GetCharacterCountBits(QRCodeType.MicroQR, version, segment.EncodingMode) >= 0))
                continue;

            isEncodable = true;
            var effectiveECLevel = MicroQRVersion.ResolveECLevel(version, ecLevel);
            var bitCount = QRSymbolFormat.GetBitCount(segments, QRCodeType.MicroQR, version);
            if (bitCount >= 0 && bitCount <= MicroQRVersion.GetDataBitCapacity(version, effectiveECLevel))
            {
                var buffer = new BitBuffer();
                QRSymbolFormat.Write(buffer, segments, QRCodeType.MicroQR, version);
                return Build(buffer, version, effectiveECLevel);
            }
        }

        throw CreateException(isEncodable, ecLevel, minVersion, maxVersion, "The segments have a mode that a Micro QR code of version {0} cannot encode with the error correction level {1}: M1 holds a single numeric segment, M2 numeric and alphanumeric segments.");
    }

    private static InvalidOperationException CreateException(bool isEncodable, ErrorCorrectionLevel ecLevel, int minVersion, int maxVersion, [StringSyntax(StringSyntaxAttribute.CompositeFormat)] string unsupportedMessage)
    {
        var range = minVersion == maxVersion ? $"M{maxVersion}" : $"M{minVersion} to M{maxVersion}";
        if (!isEncodable)
            return new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, unsupportedMessage, range, ecLevel));

        if (minVersion == 1 && maxVersion == 4)
            return new InvalidOperationException("The data is too long to be encoded in a Micro QR code.");

        return new InvalidOperationException($"The data is too long to be encoded in a Micro QR code of version {range}.");
    }

    private static QRCode Build(BitBuffer data, int version, ErrorCorrectionLevel ecLevel)
    {
        AddTerminatorAndPadding(data, version, ecLevel);

        // The data codewords, then the error correction codewords: there is a single block
        Span<byte> codewords = stackalloc byte[MaximumCodewords + QRSymbolLayout.CodewordPadding];
        codewords = codewords[..(MicroQRVersion.GetTotalCodewords(version) + QRSymbolLayout.CodewordPadding)];
        codewords.Clear();
        data.CopyTo(codewords);
        var dataLength = MicroQRVersion.GetDataCodewords(version, ecLevel);
        GaloisField.ComputeRemainder(codewords[..dataLength], codewords.Slice(dataLength, MicroQRVersion.GetECCodewords(version, ecLevel)));
        if (version % 2 is 1)
        {
            RemoveHalfCodeword(codewords, dataLength - 1);
        }

        return new QRCode(BuildMatrix(codewords, version, ecLevel), version, QRCodeType.MicroQR, ecLevel);
    }

    private static void AddTerminatorAndPadding(BitBuffer buffer, int version, ErrorCorrectionLevel ecLevel)
    {
        var dataCodewords = MicroQRVersion.GetDataCodewords(version, ecLevel);
        var terminatorMaxBits = MicroQRVersion.GetTerminatorBits(version);
        if (version % 2 == 0)
        {
            DataEncoderHelper.AddTerminatorAndPadding(buffer, dataCodewords * 8, terminatorMaxBits);
            return;
        }

        // In M1 and M3 the last data codeword has 4 bits (ISO/IEC 18004, 7.4.10). It is stored in the high nibble of the
        // last byte, the low nibble being 0, which is also how the error correction sees it. The pad codewords fill the
        // full codewords only: the 4-bit codeword is padded with 0000.
        var fullCodewordBits = (dataCodewords - 1) * 8;
        var capacityBits = fullCodewordBits + 4;
        if (buffer.BitCount > capacityBits)
            throw new InvalidOperationException("The data is too long to be encoded in a Micro QR code.");

        buffer.Append(0, Math.Min(terminatorMaxBits, capacityBits - buffer.BitCount));
        if (buffer.BitCount <= fullCodewordBits)
        {
            DataEncoderHelper.AddTerminatorAndPadding(buffer, fullCodewordBits, terminatorMaxBits: 0);
        }

        buffer.Append(0, (dataCodewords * 8) - buffer.BitCount);
    }

    // The symbol does not have the low nibble of the 4-bit codeword: moves the bits of the next codewords in its place
    private static void RemoveHalfCodeword(Span<byte> codewords, int index)
    {
        for (; index + 1 < codewords.Length; index++)
        {
            codewords[index] = (byte)((codewords[index] & 0xF0) | (codewords[index + 1] >> 4));
            codewords[index + 1] <<= 4;
        }
    }

    /// <summary>Reads the codewords of a symbol. The 4-bit data codeword of the versions M1 and M3 has its bits in the high nibble.</summary>
    public static void ReadCodewords(bool[,] modules, int version, ErrorCorrectionLevel ecLevel, int maskPattern, Span<byte> codewords)
    {
        var layout = QRSymbolLayout.GetMicroQR(version);
        Span<ulong> columns = stackalloc ulong[layout.FunctionModules.Length];
        ModuleMatrix.ReadColumns(modules, columns, QRSymbolLayout.WordsPerColumn);
        ApplyMask(columns, version, maskPattern);
        layout.ReadData(columns, codewords);
        if (version % 2 is 1)
        {
            InsertHalfCodeword(codewords, MicroQRVersion.GetDataCodewords(version, ecLevel) - 1);
        }
    }

    // The inverse of RemoveHalfCodeword
    private static void InsertHalfCodeword(Span<byte> codewords, int index)
    {
        for (var i = codewords.Length - 1; i > index; i--)
        {
            codewords[i] = (byte)((codewords[i - 1] << 4) | (codewords[i] >> 4));
        }

        codewords[index] &= 0xF0;
    }

    /// <summary>
    /// Builds the Micro QR matrix using the mask with the highest score, per ISO/IEC 18004 section 7.8.3.2.
    /// </summary>
    /// <remarks>
    /// Micro QR maximises its mask score, unlike standard QR which minimises a penalty. Flipping
    /// this comparison to match <see cref="MaskEvaluator.BuildMatrix"/> would silently degrade
    /// every Micro QR symbol.
    /// The function patterns and unmasked data are placed once, and only the mask with the best score is applied. When several
    /// masks have the same score, the lowest mask number wins.
    /// </remarks>
    private static ModuleMatrix BuildMatrix(ReadOnlySpan<byte> paddedCodewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var layout = QRSymbolLayout.GetMicroQR(version);
        Span<ulong> columns = stackalloc ulong[layout.FunctionModules.Length];
        layout.FunctionModules.CopyTo(columns);
        layout.PlaceData(paddedCodewords, columns);

        var bestMask = 0;
        var bestScore = -1;
        for (var mask = 0; mask < MaskCount; mask++)
        {
            var score = EvaluateMaskScore(columns, GetMask(version, mask), layout.Width);
            if (score > bestScore)
            {
                bestScore = score;
                bestMask = mask;
            }
        }

        ApplyMask(columns, version, bestMask);
        MicroQRFormatInfo.Place(columns, MicroQRVersion.GetSymbolNumber(version, ecLevel), bestMask);
        return ModuleMatrix.FromColumns(columns, QRSymbolLayout.WordsPerColumn, layout.Height, layout.Width);
    }

    /// <summary>
    /// Gets the score of a mask (<see cref="MicroQRMatrixBuilder.EvaluateMaskScore"/>). It only reads the last row and the last
    /// column, after their first module, which the format information does not cross.
    /// </summary>
    private static int EvaluateMaskScore(ReadOnlySpan<ulong> columns, ReadOnlySpan<ulong> mask, int size)
    {
        var last = size - 1;
        var lastColumn = last * QRSymbolLayout.WordsPerColumn;
        var darkInLastColumn = BitOperations.PopCount((columns[lastColumn] ^ mask[lastColumn]) >> 1);
        var darkInLastRow = 0;
        for (var index = QRSymbolLayout.WordsPerColumn; index <= lastColumn; index += QRSymbolLayout.WordsPerColumn)
        {
            darkInLastRow += (int)((columns[index] ^ mask[index]) >> last);
        }

        return (Math.Min(darkInLastRow, darkInLastColumn) * 16) + Math.Max(darkInLastRow, darkInLastColumn);
    }

    /// <summary>Flips the data modules that a mask selects.</summary>
    public static void ApplyMask(Span<ulong> columns, int version, int maskPattern)
    {
        var mask = GetMask(version, maskPattern);
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] ^= mask[i];
        }
    }

    private static ulong[] GetMask(int version, int maskPattern)
    {
        // Two threads may create a mask at the same time: they get equal masks
        ref var mask = ref Masks[(version * MaskCount) + maskPattern];
        var result = Volatile.Read(ref mask);
        if (result is null)
        {
            result = QRSymbolLayout.GetMicroQR(version).CreateMask((row, column) => MicroQRMatrixBuilder.IsMasked(maskPattern, row, column));
            Volatile.Write(ref mask, result);
        }

        return result;
    }
}
