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
    }

    public int[][] Patterns { get; }

    public int Elements { get; }

    public int[] Minimums { get; }

    public int[] Maximums { get; }

    public int Length => Patterns.Length;

    public int[] this[int index] => Patterns[index];
}
