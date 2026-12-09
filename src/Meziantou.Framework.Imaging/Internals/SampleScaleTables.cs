namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Tables that scale unsigned integer samples of 1 to 16 bits to the nearest 8 or 16-bit sample,
/// <c>table[v] = (v × targetMax + max / 2) / max</c> with <c>max = 2^bits - 1</c>: one lookup instead of a 64-bit division per
/// sample. A table is built once per process, on first use.
/// </summary>
internal static class SampleScaleTables
{
    private static readonly ushort[]?[] To16BitTables = new ushort[]?[17];
    private static readonly ushort[]?[] To8BitTables = new ushort[]?[9];

    /// <summary>Gets the table that scales <paramref name="bits"/>-bit samples (1 to 16) to 16-bit samples: <c>2^bits</c> values.</summary>
    public static ushort[] GetTo16Bit(int bits) => Get(To16BitTables, bits, ushort.MaxValue);

    /// <summary>Gets the table that scales <paramref name="bits"/>-bit samples (1 to 8) to 8-bit samples: <c>2^bits</c> values.</summary>
    public static ushort[] GetTo8Bit(int bits) => Get(To8BitTables, bits, byte.MaxValue);

    private static ushort[] Get(ushort[]?[] tables, int bits, int targetMax)
    {
        var table = Volatile.Read(ref tables[bits]);
        if (table is null)
        {
            // Threads that race build equal tables: any of them can be kept
            var max = (1 << bits) - 1;
            var half = max / 2;
            table = new ushort[max + 1];
            for (var value = 0; value < table.Length; value++)
            {
                table[value] = (ushort)((((long)value * targetMax) + half) / max);
            }

            Volatile.Write(ref tables[bits], table);
        }

        return table;
    }

    /// <summary>Scales a sample to the sample of the destination layout.</summary>
    internal interface IScaler
    {
        ushort Scale(uint value);
    }

    /// <summary>Keeps the samples whose depth is the one of the destination layout.</summary>
    internal readonly struct Identity : IScaler
    {
        public ushort Scale(uint value) => (ushort)value;
    }

    /// <summary>Scales the samples with a table of <see cref="SampleScaleTables"/>; a sample must be at most the largest value of its depth.</summary>
    internal readonly struct Table(ushort[] table) : IScaler
    {
        public ushort Scale(uint value) => table[value];
    }
}
