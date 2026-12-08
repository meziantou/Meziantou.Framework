namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>Patterns of the same number of elements, and the narrowest and widest width of each element among them.</summary>
internal sealed class PatternSet
{
    public PatternSet(int[][] patterns)
    {
        Patterns = patterns;
        Elements = patterns[0].Length;
        Minimums = new int[Elements];
        Maximums = new int[Elements];
        for (var i = 0; i < Elements; i++)
        {
            Minimums[i] = int.MaxValue;
            Maximums[i] = int.MinValue;
            foreach (var pattern in patterns)
            {
                if (pattern.Length != Elements)
                    throw new ArgumentException("The patterns must have the same number of elements.", nameof(patterns));

                Minimums[i] = Math.Min(Minimums[i], pattern[i]);
                Maximums[i] = Math.Max(Maximums[i], pattern[i]);
            }
        }

        MinimumWidths = [.. Minimums.Select(width => (double)width)];
        MaximumWidths = [.. Maximums.Select(width => (double)width)];
        if (patterns.Length > 128)
            throw new ArgumentException("A set has 128 patterns at most.", nameof(patterns));

        All = patterns.Length is 128 ? UInt128.MaxValue : (UInt128.One << patterns.Length) - 1;
        _offsets = new int[Elements];
        var count = 0;
        for (var i = 0; i < Elements; i++)
        {
            _offsets[i] = count;
            count += Maximums[i] - Minimums[i] + 1;
        }

        _widthPatterns = new UInt128[count];
        for (var p = 0; p < patterns.Length; p++)
        {
            for (var i = 0; i < Elements; i++)
            {
                _widthPatterns[_offsets[i] + patterns[p][i] - Minimums[i]] |= UInt128.One << p;
            }
        }
    }

    // The patterns whose element has a width, for each element and each of its widths from the narrowest one
    private readonly UInt128[] _widthPatterns;
    private readonly int[] _offsets;

    public int[][] Patterns { get; }

    public int Elements { get; }

    public int[] Minimums { get; }

    public int[] Maximums { get; }

    /// <summary>Gets <see cref="Minimums"/> as doubles: the tests of the runs compare doubles.</summary>
    public double[] MinimumWidths { get; }

    /// <summary>Gets <see cref="Maximums"/> as doubles: the tests of the runs compare doubles.</summary>
    public double[] MaximumWidths { get; }

    public int Length => Patterns.Length;

    public int[] this[int index] => Patterns[index];

    /// <summary>Gets the set of all the patterns: bit <c>p</c> is pattern <c>p</c>.</summary>
    public UInt128 All { get; }

    /// <summary>Gets the set of the patterns whose element is <paramref name="width"/> modules wide, between the narrowest and the widest width of the element.</summary>
    public UInt128 GetPatterns(int element, int width) => _widthPatterns[_offsets[element] + width - Minimums[element]];
}
