using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.MicroQR;

internal sealed class MicroQRMatrixBuilder
{
    private const int MaskCount = 4;

    // The size of the largest symbol (M4)
    private const int MaxSize = 17;

    private static readonly bool[] MaskPatterns = CreateMaskPatterns();

    private readonly int _version;
    private readonly int _size;
    private readonly bool[,] _modules;
    private readonly bool[,] _isReserved;

    public MicroQRMatrixBuilder(int version)
    {
        _version = version;
        _size = MicroQRVersion.GetSideLength(version);
        _modules = new bool[_size, _size];
        _isReserved = new bool[_size, _size];
    }

    public int Size => _size;
    public bool[,] Modules => _modules;
    public bool[,] IsReserved => _isReserved;

    /// <summary>
    /// Places everything that does not depend on the mask: function patterns and unmasked data.
    /// The format information area is reserved but left empty; use <see cref="ApplyMask"/> and <see cref="PlaceFormatInfo"/> to complete the symbol.
    /// </summary>
    public void PlaceFunctionPatternsAndData(byte[] codewords, ErrorCorrectionLevel ecLevel)
    {
        PlaceFinderPattern();
        PlaceSeparators();
        PlaceTimingPatterns();
        ReserveFormatInfoArea();
        PlaceDataBits(codewords, ecLevel);
    }

    private void PlaceFinderPattern()
    {
        // Single finder pattern at top-left (0,0), 7x7
        for (var r = 0; r < 7; r++)
        {
            for (var c = 0; c < 7; c++)
            {
                var isDark = r == 0 || r == 6 || c == 0 || c == 6 ||
                    (r >= 2 && r <= 4 && c >= 2 && c <= 4);
                SetModule(r, c, isDark, reserved: true);
            }
        }
    }

    private void PlaceSeparators()
    {
        // Horizontal separator: row 7, cols 0-7
        for (var c = 0; c <= 7; c++)
        {
            SetModule(7, c, false, reserved: true);
        }

        // Vertical separator: col 7, rows 0-7 (row 7 already set above)
        for (var r = 0; r < 7; r++)
        {
            SetModule(r, 7, false, reserved: true);
        }
    }

    private void PlaceTimingPatterns()
    {
        // Horizontal timing pattern: row 0, cols 8 to size-1
        for (var c = 8; c < _size; c++)
        {
            var isDark = c % 2 == 0;
            SetModule(0, c, isDark, reserved: true);
        }

        // Vertical timing pattern: col 0, rows 8 to size-1
        for (var r = 8; r < _size; r++)
        {
            var isDark = r % 2 == 0;
            SetModule(r, 0, isDark, reserved: true);
        }
    }

    private void ReserveFormatInfoArea()
    {
        // Format info is placed along row 8 (cols 1-8) and col 8 (rows 1-8)
        // Reserve these positions
        for (var i = 1; i <= 8; i++)
        {
            SetReserved(8, i);  // Row 8, cols 1-8
            SetReserved(i, 8);  // Col 8, rows 1-8
        }
    }

    public void PlaceDataBits(byte[] codewords, ErrorCorrectionLevel ecLevel)
    {
        var hasD4mBlock = _version % 2 == 1;
        var d4mBlockIndex = _version == 1 ? 3 : (ecLevel == ErrorCorrectionLevel.L ? 11 : 9);
        var codewordIndex = 0;
        var bitPosition = 7;

        // Zigzag pattern from bottom-right, moving upward in column pairs.
        // Column 0 is skipped (timing pattern), analogous to column 6 in regular QR.
        var col = _size - 1;
        while (col >= 0)
        {
            // Skip column 0 (timing pattern column)
            if (col == 0)
            {
                col--;
                continue;
            }

            for (var row = 0; row < _size; row++)
            {
                // Determine direction: columns are processed in pairs from right edge.
                // The pair index from the right determines upward/downward direction.
                // We need to account for the skipped column 0.
                // Column pairs (right to left, skipping col 0):
                //   col size-1, size-2 (pair 0) -> upward
                //   col size-3, size-4 (pair 1) -> downward
                //   ...etc
                // For Micro QR with col 0 skipped, the pair index is:
                //   pairIndex = (size - 1 - col) / 2
                // Even pairs go upward, odd pairs go downward.
                var pairIndex = (_size - 1 - col) / 2;
                var isUpward = pairIndex % 2 == 0;
                var actualRow = isUpward ? _size - 1 - row : row;

                // Right column of the pair
                if (!_isReserved[actualRow, col])
                {
                    _modules[actualRow, col] = TryReadBit(codewords, ref codewordIndex, ref bitPosition, hasD4mBlock, d4mBlockIndex);
                }

                // Left column of the pair
                if (col - 1 >= 1 && !_isReserved[actualRow, col - 1])
                {
                    _modules[actualRow, col - 1] = TryReadBit(codewords, ref codewordIndex, ref bitPosition, hasD4mBlock, d4mBlockIndex);
                }
            }

            col -= 2;
        }
    }

    /// <summary>
    /// Reads the codewords from the data modules, in the order of <see cref="PlaceDataBits"/>. The modules must be unmasked.
    /// The 4-bit codeword of M1 and M3 is in the high nibble of its byte.
    /// </summary>
    public byte[] ReadDataBits(ErrorCorrectionLevel ecLevel)
    {
        var codewords = new byte[MicroQRVersion.GetTotalCodewords(_version)];
        var hasD4mBlock = _version % 2 == 1;
        var d4mBlockIndex = _version == 1 ? 3 : (ecLevel == ErrorCorrectionLevel.L ? 11 : 9);
        var codewordIndex = 0;
        var bitPosition = 7;

        for (var col = _size - 1; col >= 1; col -= 2)
        {
            var isUpward = ((_size - 1 - col) / 2) % 2 == 0;
            for (var row = 0; row < _size; row++)
            {
                var actualRow = isUpward ? _size - 1 - row : row;
                for (var offset = 0; offset < 2 && col - offset >= 1; offset++)
                {
                    if (_isReserved[actualRow, col - offset] || codewordIndex >= codewords.Length)
                        continue;

                    if (_modules[actualRow, col - offset])
                    {
                        codewords[codewordIndex] |= (byte)(1 << bitPosition);
                    }

                    bitPosition--;
                    if (bitPosition < GetLowestBitOfCodeword(codewordIndex + 1, hasD4mBlock, d4mBlockIndex))
                    {
                        codewordIndex++;
                        bitPosition = 7;
                    }
                }
            }
        }

        return codewords;
    }

    /// <summary>
    /// Flips the data modules selected by the mask pattern. Applying the same mask twice restores the unmasked data.
    /// </summary>
    public void ApplyMask(int maskPattern)
    {
        if ((uint)maskPattern >= MaskCount)
            throw new ArgumentOutOfRangeException(nameof(maskPattern), $"Micro QR mask pattern must be 0-3, got {maskPattern}.");

        var pattern = MaskPatterns.AsSpan(maskPattern * MaxSize * MaxSize, MaxSize * MaxSize);
        for (var row = 0; row < _size; row++)
        {
            // The modules of a row are contiguous bytes of 0 or 1: 8 of them are flipped at a time, and p & ~r is 1 only
            // when the pattern flips a module that is not reserved
            var modules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref _modules[row, 0], _size)));
            var reserved = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref _isReserved[row, 0], _size)));
            var rowPattern = unsafe(MemoryMarshal.AsBytes(pattern.Slice(row * MaxSize, _size)));
            var col = 0;
            for (; col + sizeof(ulong) <= modules.Length; col += sizeof(ulong))
            {
                var flipped = BinaryPrimitives.ReadUInt64LittleEndian(rowPattern[col..]) & ~BinaryPrimitives.ReadUInt64LittleEndian(reserved[col..]);
                BinaryPrimitives.WriteUInt64LittleEndian(modules[col..], BinaryPrimitives.ReadUInt64LittleEndian(modules[col..]) ^ flipped);
            }

            for (; col < modules.Length; col++)
            {
                modules[col] ^= (byte)(rowPattern[col] & ~reserved[col]);
            }
        }
    }

    // The modules that each mask flips, for the largest symbol: MaskPatterns[(((mask * MaxSize) + row) * MaxSize) + col]
    private static bool[] CreateMaskPatterns()
    {
        var result = new bool[MaskCount * MaxSize * MaxSize];
        for (var mask = 0; mask < MaskCount; mask++)
        {
            for (var row = 0; row < MaxSize; row++)
            {
                for (var col = 0; col < MaxSize; col++)
                {
                    result[(((mask * MaxSize) + row) * MaxSize) + col] = ShouldApplyMask(mask, row, col);
                }
            }
        }

        return result;
    }

    private static bool ShouldApplyMask(int maskPattern, int row, int col)
    {
        return maskPattern switch
        {
            0 => row % 2 == 0,
            1 => ((row / 2) + (col / 3)) % 2 == 0,
            2 => (row * col) % 6 < 3,
            3 => (row + col + ((row * col) % 3)) % 2 == 0,
            _ => throw new ArgumentOutOfRangeException(nameof(maskPattern), $"Micro QR mask pattern must be 0-3, got {maskPattern}."),
        };
    }

    public void PlaceFormatInfo(ErrorCorrectionLevel ecLevel, int maskPattern)
    {
        var symbolNumber = MicroQRVersion.GetSymbolNumber(_version, ecLevel);
        var formatInfo = MicroQRFormatInfo.GetFormatInfo(symbolNumber, maskPattern);

        // The 15 bits run around the corner of the separator (ISO/IEC 18004, Figure 26): bits 14 to 7 along row 8 from
        // column 1 to column 8, then bits 6 to 0 up column 8 from row 7 to row 1
        for (var i = 0; i < 8; i++)
        {
            var bit = (formatInfo >> (14 - i)) & 1;
            _modules[8, 1 + i] = bit == 1;
        }

        for (var i = 0; i < 7; i++)
        {
            var bit = (formatInfo >> (6 - i)) & 1;
            _modules[7 - i, 8] = bit == 1;
        }
    }

    // Evaluate mask penalty for Micro QR.
    // Count dark modules in last row and last column (outside finder/timing area).
    // Score = min(darkLastRow, darkLastCol) * 16 + max(darkLastRow, darkLastCol)
    // Best mask = highest score.
    /// <summary>
    /// Scores a masked Micro QR symbol per ISO/IEC 18004 section 7.8.3.2.
    /// </summary>
    /// <remarks>
    /// This is a score, not a penalty: Micro QR selects the mask with the <b>highest</b> value,
    /// which is the opposite of the standard QR rule in <see cref="MaskEvaluator"/>. The score
    /// favours dark modules along the right and lower edges.
    /// </remarks>
    public static int EvaluateMaskScore(bool[,] modules, int size)
    {
        var darkInLastRow = 0;
        var darkInLastCol = 0;

        // Last row (row size-1), columns 1 to size-1 (skip col 0 = timing)
        for (var c = 1; c < size; c++)
        {
            if (modules[size - 1, c])
            {
                darkInLastRow++;
            }
        }

        // Last column (col size-1), rows 1 to size-1 (skip row 0 = timing)
        for (var r = 1; r < size; r++)
        {
            if (modules[r, size - 1])
            {
                darkInLastCol++;
            }
        }

        var min = Math.Min(darkInLastRow, darkInLastCol);
        var max = Math.Max(darkInLastRow, darkInLastCol);
        return (min * 16) + max;
    }

    /// <summary>
    /// Scores the symbol as <see cref="EvaluateMaskScore(bool[,], int)"/> would score it with the mask applied and its
    /// format information placed, without changing the modules.
    /// </summary>
    /// <remarks>
    /// The score only reads the last row and the last column, which the format information (row 8 and column 8 of a
    /// symbol of 11 modules at least) does not cross: only their modules are masked.
    /// </remarks>
    public int EvaluateMaskScore(int maskPattern)
    {
        if ((uint)maskPattern >= MaskCount)
            throw new ArgumentOutOfRangeException(nameof(maskPattern), $"Micro QR mask pattern must be 0-3, got {maskPattern}.");

        var pattern = MaskPatterns.AsSpan(maskPattern * MaxSize * MaxSize, MaxSize * MaxSize);
        var last = _size - 1;
        var darkInLastRow = 0;
        var darkInLastCol = 0;
        for (var i = 1; i < _size; i++)
        {
            if (_modules[last, i] ^ (pattern[(last * MaxSize) + i] && !_isReserved[last, i]))
            {
                darkInLastRow++;
            }

            if (_modules[i, last] ^ (pattern[(i * MaxSize) + last] && !_isReserved[i, last]))
            {
                darkInLastCol++;
            }
        }

        var min = Math.Min(darkInLastRow, darkInLastCol);
        var max = Math.Max(darkInLastRow, darkInLastCol);
        return (min * 16) + max;
    }

    private void SetModule(int row, int col, bool isDark, bool reserved)
    {
        _modules[row, col] = isDark;
        _isReserved[row, col] = reserved;
    }

    private void SetReserved(int row, int col)
    {
        _isReserved[row, col] = true;
    }

    // The 4-bit codeword of M1 and M3 is the high nibble of its byte: its bits are 7 to 4
    private static int GetLowestBitOfCodeword(int codewordIndex1Based, bool hasD4mBlock, int d4mBlockIndex)
    {
        return hasD4mBlock && codewordIndex1Based == d4mBlockIndex ? 4 : 0;
    }

    private static bool TryReadBit(byte[] codewords, ref int codewordIndex, ref int bitPosition, bool hasD4mBlock, int d4mBlockIndex)
    {
        if ((uint)codewordIndex >= (uint)codewords.Length)
        {
            return false;
        }

        var bit = ((codewords[codewordIndex] >> bitPosition) & 1) != 0;
        bitPosition--;
        if (bitPosition < GetLowestBitOfCodeword(codewordIndex + 1, hasD4mBlock, d4mBlockIndex))
        {
            codewordIndex++;
            bitPosition = 7;
        }

        return bit;
    }
}
