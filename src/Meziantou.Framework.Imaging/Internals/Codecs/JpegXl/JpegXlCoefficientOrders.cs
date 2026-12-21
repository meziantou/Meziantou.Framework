namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The orders in which the coefficients of the transforms are coded (ISO/IEC 18181-1, section I.3): the natural order of
/// each of the 13 shapes of coefficient blocks, and, for each pass, the permutations of it that <c>HfPass</c> stores for
/// some shapes and channels.
/// </summary>
/// <remarks>
/// An order gives, for each rank, the position of the coefficient in its block, whose rows are the smaller side of the
/// transform. The lowest frequencies (one per block of 8x8 samples) come first, in raster order; they are not coded with
/// the others, which follow along the diagonals of the square of the larger side, in alternating directions, keeping the
/// rows that exist in the block. The permutations are read when the frame is, and only turned into orders when a transform
/// of the frame uses them: a frame of one block may store the orders of every shape for each of its passes.
/// </remarks>
internal sealed class JpegXlCoefficientOrders : IDisposable
{
    // The units (WorkBudget) of a value of a permutation: to read it, and to find the element it stands for
    private const int UnitsPerValue = 5;
    private const int UnitsPerElement = 40;

    private readonly AllocationScope _scope;
    private readonly JpegXlWorkMeter? _meter;
    private readonly Av1PooledArray<int>?[] _natural = new Av1PooledArray<int>?[JpegXlVarDctTables.OrderCount];
    private readonly Av1PooledArray<int>?[] _custom;

    // The length of the Lehmer code that an entry of _custom holds until its order is used, or -1 once it holds the order
    private readonly int[] _codeLengths;

    /// <param name="passCount">The number of passes of the frame.</param>
    /// <param name="scope">The scope of the orders.</param>
    /// <param name="meter">Counts the work of the orders that a frame stores; <see langword="null"/> when only the natural orders are used.</param>
    public JpegXlCoefficientOrders(int passCount, AllocationScope scope, JpegXlWorkMeter? meter = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        _meter = meter;
        _codeLengths = new int[passCount * JpegXlVarDctTables.OrderCount * 3];
        _custom = new Av1PooledArray<int>?[passCount * JpegXlVarDctTables.OrderCount * 3];
    }

    /// <summary>Gets the number of coefficients of the blocks of an order.</summary>
    public static int GetSize(int order) => JpegXlVarDctTables.OrderRows[order] * JpegXlVarDctTables.OrderColumns[order] * 64;

    /// <summary>Computes the natural order of a shape of coefficient blocks.</summary>
    /// <param name="rowBlocks">The number of rows of the block, in blocks of 8 coefficients.</param>
    /// <param name="columnBlocks">The number of columns of the block, in blocks of 8 coefficients; at least <paramref name="rowBlocks"/>.</param>
    /// <param name="order">Receives the position (<c>row * columns + column</c>) of the coefficient of each rank.</param>
    public static void ComputeNaturalOrder(int rowBlocks, int columnBlocks, Span<int> order)
    {
        var columns = columnBlocks * 8;
        var ratio = columnBlocks / rowBlocks;
        var shift = System.Numerics.BitOperations.Log2((uint)ratio);
        var next = rowBlocks * columnBlocks;

        // The diagonals of the square of the larger side, from the lowest frequency: those that start on the first row or
        // column, then those that end on the last ones
        for (var diagonal = 0; diagonal < columns; diagonal++)
        {
            for (var i = 0; i <= diagonal; i++)
            {
                var (x, y) = (diagonal & 1) == 0 ? (i, diagonal - i) : (diagonal - i, i);
                if ((y & (ratio - 1)) != 0)
                    continue;

                y >>= shift;
                var rank = x < columnBlocks && y < rowBlocks ? (y * columnBlocks) + x : next++;
                order[rank] = (y * columns) + x;
            }
        }

        for (var diagonal = columns - 2; diagonal >= 0; diagonal--)
        {
            for (var i = 0; i <= diagonal; i++)
            {
                var x = columns - 1 - (diagonal - i);
                var y = columns - 1 - i;
                if ((diagonal & 1) != 0)
                {
                    (x, y) = (y, x);
                }

                if ((y & (ratio - 1)) != 0)
                    continue;

                order[next++] = ((y >> shift) * columns) + x;
            }
        }
    }

    /// <summary>Reads the orders of a pass (the start of <c>HfPass</c>).</summary>
    public void ReadPass(JpegXlBitReader reader, int pass)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var usedOrders = reader.ReadU32(0x5F, 0, 0x13, 0, 0, 0, 0, 13);
        if (usedOrders == 0)
            return;

        using var code = JpegXlEntropyCode.Read(reader, JpegXlPermutation.ContextCount, _scope);
        using var decoder = new JpegXlEntropyDecoder(code, _scope);
        decoder.Begin(reader);
        for (var order = 0; order < JpegXlVarDctTables.OrderCount; order++)
        {
            if ((usedOrders & (1u << order)) == 0)
                continue;

            for (var channel = 0; channel < 3; channel++)
            {
                var index = (((pass * JpegXlVarDctTables.OrderCount) + order) * 3) + channel;
                _custom[index]?.Dispose();
                _custom[index] = null;
                _custom[index] = ReadOrder(reader, decoder, GetSize(order), out _codeLengths[index]);
            }

            reader.EnsureNotOverrun();
        }

        decoder.EnsureFinalState();
    }

    /// <summary>Reads the Lehmer code of a permutation of the natural order: the lowest frequencies keep their place.</summary>
    /// <returns>The code, or <see langword="null"/> for the natural order.</returns>
    private Av1PooledArray<int>? ReadOrder(JpegXlBitReader reader, JpegXlEntropyDecoder decoder, int size, out int codeLength)
    {
        Av1PooledArray<int>? owned = null;
        try
        {
            var code = owned = Av1PooledArray<int>.Rent(_scope, size, clear: false);
            var skip = size / 64;
            codeLength = JpegXlPermutation.ReadLehmerCode(reader, decoder, code.Span[..size], skip);
            _meter?.Charge((long)codeLength * UnitsPerValue);
            if (codeLength == skip)
                return null;

            owned = null;
            return code;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>
    /// Gets the order of the coefficients of a channel (X, Y, B) for a pass. An order is computed on its first use, which
    /// must not be concurrent with another one.
    /// </summary>
    public ReadOnlySpan<int> GetOrder(int pass, int order, int channel)
    {
        var index = (((pass * JpegXlVarDctTables.OrderCount) + order) * 3) + channel;
        if (_custom[index] is not { } custom)
            return GetNaturalOrder(order);

        var permutation = custom.Span[..GetSize(order)];
        if (_codeLengths[index] >= 0)
        {
            var natural = GetNaturalOrder(order);
            _meter?.Charge((long)permutation.Length * UnitsPerElement);
            JpegXlPermutation.Build(permutation, _codeLengths[index], _scope);
            for (var i = 0; i < permutation.Length; i++)
            {
                permutation[i] = natural[permutation[i]];
            }

            _codeLengths[index] = -1;
        }

        return permutation;
    }

    public void Dispose()
    {
        for (var i = 0; i < _natural.Length; i++)
        {
            _natural[i]?.Dispose();
            _natural[i] = null;
        }

        for (var i = 0; i < _custom.Length; i++)
        {
            _custom[i]?.Dispose();
            _custom[i] = null;
        }
    }

    private ReadOnlySpan<int> GetNaturalOrder(int order)
    {
        var size = GetSize(order);
        var natural = _natural[order];
        if (natural is null)
        {
            Av1PooledArray<int>? owned = null;
            try
            {
                owned = Av1PooledArray<int>.Rent(_scope, size, clear: false);
                ComputeNaturalOrder(JpegXlVarDctTables.OrderRows[order], JpegXlVarDctTables.OrderColumns[order], owned.Span[..size]);
                _natural[order] = natural = owned;
                owned = null;
            }
            finally
            {
                owned?.Dispose();
            }
        }

        return natural.Span[..size];
    }
}
