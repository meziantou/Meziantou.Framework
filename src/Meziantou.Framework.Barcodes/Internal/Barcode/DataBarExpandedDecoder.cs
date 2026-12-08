using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>
/// Reads GS1 DataBar Expanded and Expanded Stacked symbols (ISO/IEC 24724, 5.4 and 7.2.5): the rows give pairs of
/// characters around their finder patterns, <see cref="TryAssemble"/> puts the pairs of the rows in order with the finder
/// sequence of the symbol and checks its check character, and the data characters are decoded as element strings.
/// </summary>
internal static class DataBarExpandedDecoder
{
    private const int CharacterModules = 17;
    private const int FinderModules = 15;

    /// <summary>The number of steps of the search of the order of the rows, for all the symbols of the scan lines.</summary>
    public const int MaximumAssemblySteps = 20_000;

    private static readonly PatternSet Finders = new([.. DataBarExpandedEncoder.FinderPatterns, .. DataBarExpandedEncoder.FinderPatterns.Select(pattern => pattern.Reverse().ToArray())]);

    [ThreadStatic]
    private static List<Pair>? s_pairs;

    /// <summary>
    /// A pair of characters: the left one, the finder pattern, and the right one when there is one (its value is -1 when
    /// there is none). The widths of a character are packed (<see cref="DataBarHelper.PackWidths"/>): most pairs read are
    /// noise, and they allocate nothing but the array of their row.
    /// </summary>
    public readonly record struct Pair(int Finder, bool IsOddPair, int LeftValue, ulong LeftWidths, int RightValue, ulong RightWidths)
    {
        public bool HasRight => RightValue >= 0;
    }

    /// <summary>The pairs of a row, in reading order.</summary>
    public sealed record Row(Pair[] Pairs, int Start, int End, double ModuleWidth)
    {
        /// <summary>Gets the first scan line that reads the row, when the caller knows it.</summary>
        public int FirstLine { get; init; }

        /// <summary>Gets the last scan line that reads the row, when the caller knows it.</summary>
        public int LastLine { get; init; }

        /// <summary>Gets whether the row is read from the right of the scan lines, when the caller knows it.</summary>
        public bool IsReversed { get; init; }

        /// <summary>Gets the position of the left edge of the row, from the left of the scan lines, when the caller knows it.</summary>
        public long Left { get; init; }

        /// <summary>Gets the position of the right edge of the row, from the left of the scan lines, when the caller knows it.</summary>
        public long Right { get; init; }

        /// <summary>Gets the values of the pairs and the direction of the row, as text: the rows that read the same data have the same signature.</summary>
        public string Signature
        {
            get
            {
                var signature = new DefaultInterpolatedStringHandler(literalLength: 0, formattedCount: 0, CultureInfo.InvariantCulture, stackalloc char[128]);
                for (var i = 0; i < Pairs.Length; i++)
                {
                    var pair = Pairs[i];
                    if (i > 0)
                    {
                        signature.AppendLiteral(";");
                    }

                    signature.AppendFormatted(pair.Finder);
                    signature.AppendLiteral(",");
                    signature.AppendFormatted(pair.IsOddPair);
                    signature.AppendLiteral(",");
                    signature.AppendFormatted(pair.LeftValue);
                    signature.AppendLiteral(",");
                    signature.AppendFormatted(pair.RightValue);
                }

                if (IsReversed)
                {
                    signature.AppendLiteral(";R");
                }

                return signature.ToStringAndClear();
            }
        }
    }

    /// <summary>Reads the pairs of a row, from the dark run of its left guard. <paramref name="isReversed"/> is the <see cref="Row.IsReversed"/> of the row.</summary>
    public static Row? TryReadRow(ScanLine line, int start, bool isReversed = false)
    {
        // The pairs being read: the row copies them, the list is reused by the next positions of the thread
        var pairs = s_pairs ??= [];

        // The left guard is a light and a dark module before a light element, or a dark and a light module before a dark one
        foreach (var offset in (ReadOnlySpan<int>)[1, 2])
        {
            pairs.Clear();
            var row = TryReadPairs(line, start, start + offset, pairs, isReversed);
            if (row is not null)
                return row;
        }

        return null;
    }

    // Reads the pairs from a position: a pair has a right character unless it ends the row (and the symbol)
    private static Row? TryReadPairs(ScanLine line, int start, int position, List<Pair> pairs, bool isReversed)
    {
        if (pairs.Count >= 11)
            return null;

        // The finder pattern first: it rejects most positions, for less than reading the character
        var finder = RunPatterns.FindBest(line, position + 8, Finders, FinderModules);
        if (finder < 0 || !TryReadCharacter(line, position, reversed: false, out var leftWidths, out var leftValue))
            return null;

        var moduleWidth = line.GetWidth(position, 13) / (CharacterModules + FinderModules);
        var afterFinder = position + 13;
        if (TryReadCharacter(line, afterFinder, reversed: true, out var rightWidths, out var rightValue))
        {
            // A wide light element of the next pair can look like the quiet zone: the row continues when it can
            pairs.Add(new Pair(finder % 6, finder >= 6, leftValue, leftWidths, rightValue, rightWidths));
            var next = afterFinder + 8;
            var row = TryReadPairs(line, start, next, pairs, isReversed);
            if (row is not null)
                return row;

            if (TryGetEnd(line, next, moduleWidth) is { } end)
                return CreateRow(line, pairs, start, end, isReversed);

            pairs.RemoveAt(pairs.Count - 1);
        }

        if (TryGetEnd(line, afterFinder, moduleWidth) is { } endAfterFinder)
        {
            pairs.Add(new Pair(finder % 6, finder >= 6, leftValue, leftWidths, -1, 0));
            return CreateRow(line, pairs, start, endAfterFinder, isReversed);
        }

        return null;
    }

    private static Row CreateRow(ScanLine line, List<Pair> pairs, int start, int end, bool isReversed)
    {
        var modules = 0;
        foreach (var pair in pairs)
        {
            modules += CharacterModules + FinderModules + (pair.HasRight ? CharacterModules : 0);
        }

        return new Row([.. pairs], start, end, line.GetWidth(start, end - start) / (modules + 2)) { IsReversed = isReversed };
    }

    // The right guard: a dark module, or a light and a dark module, then the quiet zone
    private static int? TryGetEnd(ScanLine line, int position, double moduleWidth)
    {
        bool IsGuard(int run) => run < line.Count && line.Runs[run] < moduleWidth * 2;
        // A light run that goes to the end of the line is the edge of the image: GS1 DataBar needs no quiet zone
        bool IsQuiet(int run) => run >= line.Count - 1 || line.Runs[run] > moduleWidth * 4;

        if (ScanLine.IsDark(position) && IsGuard(position) && IsQuiet(position + 1))
            return position + 1;

        if (!ScanLine.IsDark(position) && IsGuard(position) && IsGuard(position + 1) && IsQuiet(position + 2))
            return position + 2;

        return null;
    }

    private static bool TryReadCharacter(ScanLine line, int start, bool reversed, out ulong widths, out int value)
    {
        widths = 0;
        value = -1;
        Span<int> rounded = stackalloc int[8];
        if (!RunPatterns.TryRound(line, start, 8, CharacterModules, rounded))
            return false;

        if (reversed)
        {
            rounded.Reverse();
        }

        Span<int> odd = [rounded[0], rounded[2], rounded[4], rounded[6]];
        Span<int> even = [rounded[1], rounded[3], rounded[5], rounded[7]];
        var oddModules = odd[0] + odd[1] + odd[2] + odd[3];
        var group = Array.IndexOf(DataBarExpandedEncoder.OddModules, oddModules);
        if (group < 0)
            return false;

        var oddValue = DataBarWidths.GetValue(odd, oddModules, DataBarExpandedEncoder.OddWidest[group], noNarrow: false);
        var evenValue = DataBarWidths.GetValue(even, DataBarExpandedEncoder.EvenModules[group], DataBarExpandedEncoder.EvenWidest[group], noNarrow: true);
        if (oddValue < 0 || evenValue < 0)
            return false;

        value = DataBarExpandedEncoder.GroupStarts[group] + (oddValue * DataBarExpandedEncoder.Combinations[group]) + evenValue;
        widths = DataBarHelper.PackWidths(rounded);
        return true;
    }

    /// <summary>
    /// Gets whether a row can be the first row of a symbol: its first pair is the first of the finder sequence, as
    /// <see cref="TryAssemble"/> requires of the first row (it reads no symbol from rows of which none can be first).
    /// </summary>
    public static bool CanBeFirst(Row row) => row.Pairs[0] is { Finder: 0, IsOddPair: false };

    /// <summary>
    /// Puts the rows of a symbol in order: the first row starts with the check character, and the finder patterns of the
    /// pairs follow the sequence of the symbol (ISO/IEC 24724, Table 11).
    /// </summary>
    /// <param name="rows">The rows, sorted in place.</param>
    /// <param name="budget">The steps of the search that remain.</param>
    /// <returns>The rows in order and the text of the symbol, or <see langword="null"/>.</returns>
    public static (List<Row> Rows, string Text)? TryAssemble(List<Row> rows, ref int budget)
    {
        // The longest rows first: a single-row symbol is read whole rather than from parts of its row. The sort is stable,
        // the rows of a length stay in their order.
        for (var i = 1; i < rows.Count; i++)
        {
            var row = rows[i];
            var j = i - 1;
            while (j >= 0 && rows[j].Pairs.Length < row.Pairs.Length)
            {
                rows[j + 1] = rows[j];
                j--;
            }

            rows[j + 1] = row;
        }

        // The rows misread by some lines of a photograph are rows too: the combinations grow exponentially with them, and the
        // search stops after a number of steps
        foreach (var first in rows)
        {
            if (!CanBeFirst(first))
                continue;

            var pair0 = first.Pairs[0];

            // The check character gives the number of symbol characters
            var symbolCharacters = (pair0.LeftValue / 211) + 4;
            if (symbolCharacters is < 4 or > 22)
                continue;

            var pairCount = (symbolCharacters + 1) / 2;
            var sequence = DataBarExpandedEncoder.FinderSequences[pairCount - 2];
            var ordered = new List<Row>();
            var text = TryFollow(rows, first, 0, sequence, symbolCharacters, ordered, ref budget);
            if (text is not null)
                return (ordered, text);

            if (budget <= 0)
                return null;
        }

        return null;
    }

    // Follows the rows that continue the finder sequence; a complete sequence must have a valid check character, else the
    // other rows are tried (a row read in the other direction has the same finder patterns, the other way around)
    private static string? TryFollow(IReadOnlyList<Row> rows, Row row, int offset, int[] sequence, int symbolCharacters, List<Row> ordered, ref int budget)
    {
        if (--budget < 0 || offset + row.Pairs.Length > sequence.Length)
            return null;

        for (var i = 0; i < row.Pairs.Length; i++)
        {
            var pairIndex = offset + i;
            var pair = row.Pairs[i];
            if (pair.Finder != sequence[pairIndex] || pair.IsOddPair != (pairIndex % 2 is 1))
                return null;

            // Only the last pair can lack its right character, when the number of symbol characters is odd
            var hasRight = (2 * pairIndex) + 1 < symbolCharacters;
            if (pair.HasRight != hasRight)
                return null;
        }

        // The rows of a stacked symbol are read by lines in their order, or in the reverse order for an upside-down symbol
        if (ordered.Count > 0)
        {
            var previous = ordered[^1];
            var isAfter = row.FirstLine > previous.LastLine;
            var isBefore = row.LastLine < previous.FirstLine;
            if (!isAfter && !isBefore)
                return null;

            if (ordered.Count > 1 && isAfter != (previous.FirstLine > ordered[^2].LastLine))
                return null;

            // ISO/IEC 24724, 7.2.8: the rows are read in the direction of the first row, except the even rows of the rows of an
            // even number of pairs, which are read in the other direction (but a last row with an odd number of pairs): an
            // even pair read from the other side looks like an odd pair, which would let rows read the wrong way pass for
            // the next ones (the check character of the symbol has 211 values only)
            var pairsPerRow = ordered[0].Pairs.Length;
            var isLastRow = offset + row.Pairs.Length == sequence.Length;
            var isOtherDirection = ordered.Count % 2 is 1 && pairsPerRow % 2 is 0 && !(isLastRow && row.Pairs.Length % 2 is 1);
            if (row.IsReversed != (ordered[0].IsReversed ^ isOtherDirection))
                return null;

            // ISO/IEC 24724, 7.2.8: the rows start at the left of the symbol, where the first row starts in its reading
            // direction (a last row read from the left, one module to the right). The separator pattern between two rows is
            // the complement of a row: its characters and finder patterns read as a row that starts inside the symbol, and
            // whose check character passes once in 211 symbols.
            var first = ordered[0];
            var startOffset = first.IsReversed ? first.Right - row.Right : row.Left - first.Left;
            if (Math.Abs(startOffset) > 4 * first.ModuleWidth)
                return null;
        }

        ordered.Add(row);
        var next = offset + row.Pairs.Length;
        if (next == sequence.Length)
        {
            var text = TryDecode(ordered, symbolCharacters, sequence);
            if (text is not null)
                return text;
        }
        else
        {
            // The rows that continue the sequence, the nearest first: the next row of a label printed twice is the one of the
            // same label
            var nextFinder = sequence[next];
            var nextIsOdd = next % 2 is 1;
            foreach (var candidate in rows.Where(candidate => candidate.Pairs[0].Finder == nextFinder && candidate.Pairs[0].IsOddPair == nextIsOdd).OrderBy(candidate => Math.Max(0, Math.Max(candidate.FirstLine - row.LastLine, row.FirstLine - candidate.LastLine))))
            {
                var text = TryFollow(rows, candidate, next, sequence, symbolCharacters, ordered, ref budget);
                if (text is not null)
                    return text;
            }
        }

        ordered.RemoveAt(ordered.Count - 1);
        return null;
    }

    private static string? TryDecode(List<Row> rows, int symbolCharacters, int[] sequence)
    {
        var characters = new List<(int Value, ulong Widths)>(symbolCharacters);
        foreach (var pair in rows.SelectMany(row => row.Pairs))
        {
            characters.Add((pair.LeftValue, pair.LeftWidths));
            if (pair.HasRight)
            {
                characters.Add((pair.RightValue, pair.RightWidths));
            }
        }

        // ISO/IEC 24724, 7.2.6: the weights depend on the finder pattern next to the character and on its side
        var checksum = 0;
        for (var i = 1; i < symbolCharacters; i++)
        {
            var pair = i / 2;
            var weightRow = (4 * sequence[pair]) + (pair % 2 == 0 ? 0 : 2) + (i % 2) - 1;
            for (var j = 0; j < 8; j++)
            {
                checksum += DataBarHelper.GetChecksumWeight((weightRow * 8) + j, 211) * DataBarHelper.GetPackedWidth(characters[i].Widths, j);
            }
        }

        if ((211 * (symbolCharacters - 4)) + (checksum % 211) != characters[0].Value)
            return null;

        var bits = new List<bool>((symbolCharacters - 1) * 12);
        for (var i = 1; i < symbolCharacters; i++)
        {
            if (characters[i].Value > 4095)
                return null;

            for (var j = 11; j >= 0; j--)
            {
                bits.Add(((characters[i].Value >> j) & 1) != 0);
            }
        }

        return DataBarExpandedBitDecoder.Decode(bits, symbolCharacters);
    }
}
