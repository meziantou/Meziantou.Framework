using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A variable-length code that switches between a few fixed tables, depending on the symbols read so far (ITU-T T.832
/// clauses 8.7.20 and 8.12).
/// </summary>
/// <remarks>Ported from <c>image/sys/adapthuff.c</c> of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md).</remarks>
internal sealed class JpegXrAdaptiveVlc
{
    private const int RootBits = 5;
    private const int Threshold = 8;
    private const int MaxDiscriminant = 64;

    private readonly int _symbolCount;
    private readonly short[][] _tables;
    private readonly sbyte[][] _deltas;
    private readonly bool _hasSecondDiscriminant;
    private short[] _table;
    private sbyte[]? _delta;
    private sbyte[]? _delta2;
    private int _tableIndex;
    private int _discriminant;
    private int _discriminant2;
    private int _lowerBound;
    private int _upperBound;

    /// <summary>Creates a code.</summary>
    /// <param name="symbolCount">The number of symbols: 4, 5, 6, 7, 8, 9 or 12.</param>
    public JpegXrAdaptiveVlc(int symbolCount)
    {
        _symbolCount = symbolCount;
        _tables = GetDecodingTables(symbolCount);
        _deltas = GetDeltas(symbolCount);
        _hasSecondDiscriminant = symbolCount is 6 or 12;
        _table = _tables[0];
        Reset();
    }

    /// <summary>Gets the index of the table in use.</summary>
    public int TableIndex => _tableIndex;

    /// <summary>Goes back to the initial table, at the start of a tile.</summary>
    public void Reset()
    {
        _tableIndex = _hasSecondDiscriminant ? 1 : 0;
        _discriminant = 0;
        _discriminant2 = 0;
        SelectTable();
    }

    /// <summary>Chooses the table of the next symbols from the discriminants (T.832 clause 8.12.1).</summary>
    public void Adapt()
    {
        var high = _hasSecondDiscriminant ? _discriminant2 : _discriminant;
        if (_discriminant < _lowerBound)
        {
            _tableIndex--;
            _discriminant = 0;
            _discriminant2 = 0;
        }
        else if (high > _upperBound)
        {
            _tableIndex++;
            _discriminant = 0;
            _discriminant2 = 0;
        }
        else
        {
            _discriminant = Math.Clamp(_discriminant, -MaxDiscriminant, MaxDiscriminant);
            _discriminant2 = Math.Clamp(_discriminant2, -MaxDiscriminant, MaxDiscriminant);
            return;
        }

        SelectTable();
    }

    /// <summary>Reads a symbol and updates the discriminants.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(JpegXrBitReader reader)
    {
        var symbol = Decode(reader);
        Count(symbol);
        return symbol;
    }

    /// <summary>Updates the discriminants for a symbol.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Count(int symbol)
    {
        if (_delta is { } delta)
        {
            _discriminant += delta[symbol];
            if (_delta2 is { } delta2)
            {
                _discriminant2 += delta2[symbol];
            }
        }
    }

    /// <summary>Reads a symbol of a code whose table never changes, without updating the discriminants.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decode(JpegXrBitReader reader)
    {
        var table = _table;
        int entry = table[(int)reader.Peek(RootBits)];
        if (entry >= 0)
        {
            reader.Skip(entry & 7);
            return entry >> 3;
        }

        reader.Skip(RootBits);
        do
        {
            entry = table[entry + 32768 + (int)reader.Read(1)];
        }
        while (entry < 0);

        return entry;
    }

    private void SelectTable()
    {
        var index = _tableIndex;
        _table = _tables[index];
        _lowerBound = index == 0 ? int.MinValue : -Threshold;
        _upperBound = index == _tables.Length - 1 ? 1 << 30 : Threshold;
        if (_deltas.Length == 0)
        {
            _delta = null;
        }
        else if (_hasSecondDiscriminant)
        {
            _delta = _deltas[index == 0 ? 0 : index - 1];
            _delta2 = _deltas[index == _tables.Length - 1 ? index - 1 : index];
        }
        else
        {
            _delta = _deltas[0];
        }
    }

    /// <summary>Gets the code of each symbol in the table in use: its bits and its length.</summary>
    public (int Code, int Length) GetCode(int symbol)
    {
        var codes = CodeTables[_symbolCount][_tableIndex];
        return (codes[symbol * 2], codes[(symbol * 2) + 1]);
    }

    private static readonly Dictionary<int, byte[][]> CodeTables = new()
    {
        [4] = [[1, 1, 1, 2, 0, 3, 1, 3]],
        [5] = [[1, 1, 1, 2, 1, 3, 0, 4, 1, 4], [1, 1, 0, 3, 1, 3, 2, 3, 3, 3]],
        [6] = [[1, 1, 0, 5, 1, 3, 1, 5, 1, 2, 1, 4], [1, 2, 0, 4, 2, 2, 1, 4, 3, 2, 1, 3], [0, 4, 1, 4, 1, 2, 2, 2, 3, 2, 1, 3], [0, 5, 1, 5, 1, 2, 1, 1, 1, 4, 1, 3]],
        [7] = [[1, 2, 2, 2, 3, 2, 1, 3, 1, 4, 0, 5, 1, 5], [1, 1, 1, 2, 1, 3, 1, 4, 1, 5, 0, 6, 1, 6]],
        [8] = [[2, 2, 1, 3, 1, 5, 1, 4, 3, 2, 2, 3, 0, 5, 3, 3]],
        [9] = [[2, 3, 0, 5, 2, 4, 1, 5, 2, 5, 1, 1, 3, 3, 3, 5, 3, 4], [1, 1, 1, 3, 2, 3, 1, 4, 1, 6, 3, 3, 1, 5, 0, 7, 1, 7]],
        [12] =
        [
            [1, 5, 1, 6, 0, 7, 1, 7, 4, 5, 2, 3, 5, 5, 1, 1, 6, 5, 1, 4, 7, 5, 3, 3],
            [2, 4, 2, 5, 0, 6, 1, 6, 3, 4, 2, 3, 3, 5, 3, 2, 3, 3, 4, 3, 1, 5, 5, 3],
            [3, 2, 1, 3, 0, 7, 1, 7, 1, 5, 2, 3, 2, 7, 3, 3, 4, 3, 5, 3, 3, 7, 1, 4],
            [1, 3, 3, 2, 0, 7, 1, 5, 2, 5, 2, 3, 1, 7, 3, 3, 3, 5, 4, 3, 1, 6, 5, 3],
            [2, 3, 1, 1, 1, 7, 1, 4, 2, 7, 3, 3, 0, 8, 2, 4, 3, 7, 3, 4, 1, 8, 1, 5],
        ],
    };

    private static readonly Dictionary<int, short[][]> DecodingTables = CreateDecodingTables();

    private static short[][] GetDecodingTables(int symbolCount) => DecodingTables[symbolCount];

    /// <summary>
    /// Builds the decoding tables from the codes. An entry indexed by the next 5 bits is <c>symbol * 8 + length</c>, or the
    /// negative offset of a pair of entries, indexed by the next bit, for a longer code.
    /// </summary>
    private static Dictionary<int, short[][]> CreateDecodingTables()
    {
        var result = new Dictionary<int, short[][]>();
        foreach (var (symbolCount, tables) in CodeTables)
        {
            result[symbolCount] = Array.ConvertAll(tables, CreateDecodingTable);
        }

        return result;
    }

    private static short[] CreateDecodingTable(byte[] codes)
    {
        var table = new List<short>(new short[1 << RootBits]);
        for (var symbol = 0; symbol < codes.Length / 2; symbol++)
        {
            int code = codes[symbol * 2];
            int length = codes[(symbol * 2) + 1];
            if (length <= RootBits)
            {
                var start = code << (RootBits - length);
                for (var i = 0; i < 1 << (RootBits - length); i++)
                {
                    table[start + i] = (short)((symbol << 3) | length);
                }

                continue;
            }

            var index = code >> (length - RootBits);
            for (var bit = length - RootBits - 1; bit >= 0; bit--)
            {
                if (table[index] == 0)
                {
                    table[index] = (short)(table.Count - 32768);
                    table.Add(0);
                    table.Add(0);
                }

                index = table[index] + 32768 + ((code >> bit) & 1);
            }

            table[index] = (short)symbol;
        }

        return [.. table];
    }

    private static readonly sbyte[][] Deltas5 = [[0, -1, 0, 1, 1]];
    private static readonly sbyte[][] Deltas6 = [[-1, 1, 1, 1, 0, 1], [-2, 0, 0, 2, 0, 0], [-1, -1, 0, 1, -2, 0]];
    private static readonly sbyte[][] Deltas7 = [[1, 0, -1, -1, -1, -1, -1]];
    private static readonly sbyte[][] Deltas9 = [[2, 2, 1, 1, -1, -2, -2, -2, -3]];

    private static readonly sbyte[][] Deltas12 =
    [
        [1, 1, 1, 1, 1, 0, 0, -1, 2, 1, 0, 0],
        [2, 2, -1, -1, -1, 0, -2, -1, 0, 0, -2, -1],
        [-1, 1, 0, 2, 0, 0, 0, 0, -2, 0, 1, 1],
        [0, 1, 0, 1, -2, 0, -1, -1, -2, -1, -2, -2],
    ];

    // The codes of 4 and 8 symbols have a single table
    private static sbyte[][] GetDeltas(int symbolCount) => symbolCount switch
    {
        5 => Deltas5,
        6 => Deltas6,
        7 => Deltas7,
        9 => Deltas9,
        12 => Deltas12,
        _ => [],
    };
}
