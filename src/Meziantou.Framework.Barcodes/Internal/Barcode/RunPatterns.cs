namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>Matches runs of a scan line with the patterns of a symbology: widths in modules.</summary>
internal static class RunPatterns
{
    // A run measured more than this far from the width of the pattern, in modules, does not match
    private const double MaxDeviation = 0.75;

    /// <summary>
    /// Finds the pattern closest to the runs, once the runs are scaled to the modules of the patterns.
    /// </summary>
    /// <returns>The index of the pattern, or -1 when no pattern is close enough.</returns>
    public static int FindBest(ScanLine line, int start, PatternSet patterns, int modules)
    {
        if (!TryGetScale(line, start, patterns.Elements, modules, out var scale) || !IsInBounds(line, start, patterns, scale))
            return -1;

        // The patterns whose widths are each close enough to their run, with the test of TryGetError: the others fail it.
        // A run is close enough to two widths at most: the whole widths from value - MaxDeviation to value + MaxDeviation.
        // The bounds are exact for the values of runs (a few modules), and the subtractions of the test are exact then too.
        var candidates = patterns.All;
        var runs = line.Runs.Slice(start, patterns.Elements);
        for (var i = 0; i < runs.Length; i++)
        {
            var value = runs[i] * scale;
            var (first, last) = (patterns.Minimums[i], patterns.Maximums[i]);
            if (double.IsFinite(value) && Math.Abs(value) < 1 << 20)
            {
                first = Math.Max(first, (int)Math.Ceiling(value - MaxDeviation));
                last = Math.Min(last, (int)Math.Floor(value + MaxDeviation));
            }

            var accepted = UInt128.Zero;
            for (var width = first; width <= last; width++)
            {
                if (!(Math.Abs(value - width) > MaxDeviation))
                {
                    accepted |= patterns.GetPatterns(i, width);
                }
            }

            candidates &= accepted;
            if (candidates == UInt128.Zero)
                return -1;
        }

        // In the order of the patterns: the first of the closest ones wins
        var best = -1;
        var bestError = double.MaxValue;
        while (candidates != UInt128.Zero)
        {
            var p = (int)UInt128.TrailingZeroCount(candidates);
            candidates &= candidates - UInt128.One;
            if (TryGetError(line, start, patterns[p], scale, out var error) && error < bestError)
            {
                bestError = error;
                best = p;
            }
        }

        return best;
    }

    /// <summary>
    /// Gets whether one of the patterns is close enough to the runs to be the result of <see cref="FindBest"/> on a set that
    /// contains them: a cheap test before it, when only these patterns are wanted. Their own bounds are tighter than those
    /// of the whole set.
    /// </summary>
    public static bool IsAnyClose(ScanLine line, int start, PatternSet patterns, int modules)
    {
        if (!TryGetScale(line, start, patterns.Elements, modules, out var scale) || !IsInBounds(line, start, patterns, scale))
            return false;

        for (var p = 0; p < patterns.Length; p++)
        {
            if (TryGetError(line, start, patterns[p], scale, out _))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets whether each run is close enough to the width of its element in one of the patterns at least: when it is not,
    /// <see cref="TryGetError"/> fails for every pattern. A deviation from the narrowest width of an element bounds those
    /// from the other widths, as the rounding of the subtraction keeps the order.
    /// </summary>
    private static bool IsInBounds(ScanLine line, int start, PatternSet patterns, double scale)
    {
        var runs = line.Runs.Slice(start, patterns.Elements);
        var minimums = patterns.MinimumWidths.AsSpan(0, runs.Length);
        var maximums = patterns.MaximumWidths.AsSpan(0, runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            var value = runs[i] * scale;
            if (value - minimums[i] < -MaxDeviation || value - maximums[i] > MaxDeviation)
                return false;
        }

        return true;
    }

    private static bool TryGetScale(ScanLine line, int start, int count, int modules, out double scale)
    {
        scale = 0;
        if (start + count > line.Count)
            return false;

        scale = modules / line.GetWidth(start, count);
        return !double.IsInfinity(scale);
    }

    // The squared deviation of the runs from a pattern, or false when a run is too far from its width
    private static bool TryGetError(ScanLine line, int start, ReadOnlySpan<int> pattern, double scale, out double error)
    {
        var runs = line.Runs.Slice(start, pattern.Length);
        error = 0;
        for (var i = 0; i < runs.Length; i++)
        {
            var deviation = (runs[i] * scale) - pattern[i];
            if (Math.Abs(deviation) > MaxDeviation)
                return false;

            error += deviation * deviation;
        }

        return true;
    }

    /// <summary>Gets whether the runs match one pattern.</summary>
    public static bool Matches(ScanLine line, int start, ReadOnlySpan<int> pattern)
    {
        var modules = 0;
        foreach (var width in pattern)
        {
            modules += width;
        }

        return TryGetScale(line, start, pattern.Length, modules, out var scale) && TryGetError(line, start, pattern, scale, out _);
    }

    /// <summary>
    /// Rounds the runs to whole modules, so that they are <paramref name="modules"/> modules wide in total: the runs whose
    /// rounding is the furthest from their width get the modules left over, or give the modules in excess.
    /// </summary>
    /// <returns><see langword="false"/> when a run is less than half a module, or the runs are far from whole modules.</returns>
    public static bool TryRound(ScanLine line, int start, int count, int modules, Span<int> result)
    {
        if (!TryGetScale(line, start, count, modules, out var scale))
            return false;

        // A rounded run is at most half a module over its width, and a run of less than half a module rounds up to one
        // module: only a negative run is more than a module off here. The modules are then either all added or all
        // removed, so each remainder moves one way: a run more than a module off stays so, and fails at once.
        var runs = line.Runs.Slice(start, count);
        result = result[..count];
        Span<double> remainders = stackalloc double[count];
        var total = 0;
        for (var i = 0; i < runs.Length; i++)
        {
            var value = runs[i] * scale;
            var rounded = Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));
            var remainder = value - rounded;
            if (Math.Abs(remainder) > 1)
                return false;

            result[i] = rounded;
            remainders[i] = remainder;
            total += rounded;
        }

        if (total < modules)
        {
            // Add a module where the run is the most under its width
            for (; total < modules; total++)
            {
                var index = 0;
                for (var i = 1; i < remainders.Length; i++)
                {
                    if (remainders[i] > remainders[index])
                    {
                        index = i;
                    }
                }

                result[index]++;
                remainders[index]--;
                if (remainders[index] < -1)
                    return false;
            }
        }
        else
        {
            // Remove a module where the run is the most over its width
            for (; total > modules; total--)
            {
                var index = -1;
                for (var i = 0; i < remainders.Length; i++)
                {
                    if (result[i] > 1 && (index < 0 || remainders[i] < remainders[index]))
                    {
                        index = i;
                    }
                }

                if (index < 0)
                    return false;

                result[index]--;
                remainders[index]++;
                if (remainders[index] > 1)
                    return false;
            }
        }

        return true;
    }

    /// <summary>Converts a pattern of modules, '1' for dark, to the widths of its runs.</summary>
    public static int[] FromModules(string modules)
    {
        var runs = new List<int>();
        var count = 1;
        for (var i = 1; i <= modules.Length; i++)
        {
            if (i < modules.Length && modules[i] == modules[i - 1])
            {
                count++;
                continue;
            }

            runs.Add(count);
            count = 1;
        }

        return [.. runs];
    }

    /// <summary>Converts a pattern of widths written as digits, such as "212222", to an array.</summary>
    public static int[] FromDigits(string digits)
    {
        var runs = new int[digits.Length];
        for (var i = 0; i < digits.Length; i++)
        {
            runs[i] = digits[i] - '0';
        }

        return runs;
    }
}
