using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the index of the floats of a block formatting context (see <c>ExclusionIndex</c>): the space next to the floats is
/// the one given by the floats read one by one, and moving down from one opportunity to the next one ends below the floats.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ExclusionIndexMaxLength = 512;

    [FuzzTarget("webplatform-exclusion-index")]
    [FuzzSeedSource(nameof(GetExclusionIndexSeeds))]
    public static void ExclusionIndexTarget(ReadOnlySpan<byte> data)
    {
        const int FloatLength = 4;
        const double ContainerSize = 64;
        if (data.Length > ExclusionIndexMaxLength)
        {
            data = data[..ExclusionIndexMaxLength];
        }

        // The floats: the inline position and the side, the block position, and the sizes, in quarters of px
        var floats = new List<(FloatSide Side, LogicalRect Rect)>();
        var last = 0d;
        for (; data.Length >= FloatLength; data = data[FloatLength..])
        {
            var rect = new LogicalRect(new LogicalOffset((data[0] >> 1) / 2d, (sbyte)data[1] / 4d), new LogicalSize(data[2] / 4d, (data[3] & 0x7F) / 4d));
            floats.Add(((data[0] & 1) == 0 ? FloatSide.LineLeft : FloatSide.LineRight, rect));
            last = Math.Max(last, rect.BlockEnd);
        }

        // (the floats are indexed after a few searches)
        var indexed = Create(floats);
        for (var i = 0; i < 16; i++)
        {
            indexed.GetFloatEdges(0, 0);
        }

        // The floats indexed while they are added, and some of them removed (the last ones are read one by one)
        var incremental = new ExclusionSpace();
        for (var i = 0; i < floats.Count; i++)
        {
            var snapshot = incremental.Save();
            incremental.Add(floats[^1].Side, floats[^1].Rect);
            incremental.GetFloatEdges(i, 1);
            incremental.Restore(snapshot);
            incremental.Add(floats[i].Side, floats[i].Rect);
            for (var j = 0; j < i % 12; j++)
            {
                incremental.GetFloatEdges(j, 1);
            }
        }

        foreach (var size in (ReadOnlySpan<double>)[0, 0.25, 7.5, 1000])
        {
            var position = -40d;
            for (var step = 0; ; step++)
            {
                FuzzAssert.True(step <= floats.Count, "Each step goes below a float");

                // (new floats are read one by one)
                var opportunity = indexed.GetOpportunity(position, size, 0, ContainerSize, useFloatAreas: false);
                FuzzAssert.Equal(Create(floats).GetOpportunity(position, size, 0, ContainerSize, useFloatAreas: false), opportunity, "The space next to the floats");
                FuzzAssert.Equal(Create(floats).GetFloatEdges(position, size), indexed.GetFloatEdges(position, size), "The edges of the floats");
                FuzzAssert.Equal(opportunity, incremental.GetOpportunity(position, size, 0, ContainerSize, useFloatAreas: false), "The space next to the floats indexed while they are added");
                FuzzAssert.Equal(indexed.GetFloatEdges(position, size), incremental.GetFloatEdges(position, size), "The edges of the floats indexed while they are added");

                // A line box, which only the floats that narrow its container shorten (with the index, its next position may be the
                // end of another float)
                var line = indexed.GetOpportunity(position, size, ContainerSize / 4, ContainerSize / 2, useFloatAreas: true, isLine: true);
                var expectedLine = Create(floats).GetOpportunity(position, size, ContainerSize / 4, ContainerSize / 2, useFloatAreas: true, isLine: true);
                FuzzAssert.Equal(expectedLine with { NextBlockOffset = 0 }, line with { NextBlockOffset = 0 }, "The space of a line next to the floats");
                FuzzAssert.True(line.NextBlockOffset > position && line.NextBlockOffset <= expectedLine.NextBlockOffset, "The next position of a line is not below the first float that narrows its container");
                FuzzAssert.Equal(line.InlineSize < ContainerSize / 2, line.IsShortened, "A shortened line is narrower than its container");
                if (double.IsPositiveInfinity(opportunity.NextBlockOffset))
                    break;

                FuzzAssert.True(opportunity.NextBlockOffset > position && opportunity.NextBlockOffset <= last, "The next position is the end of a float");
                position = opportunity.NextBlockOffset;
            }
        }

        static ExclusionSpace Create(List<(FloatSide Side, LogicalRect Rect)> floats)
        {
            var result = new ExclusionSpace();
            foreach (var (side, rect) in floats)
            {
                result.Add(side, rect);
            }

            return result;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExclusionIndexSeeds()
    {
        // Floats one below the other, narrower and narrower, then floats at the same positions on the two sides, without size, and large ones
        yield return ("exclusion-index-stack", [.. Enumerable.Range(0, 40).SelectMany(static i => new byte[] { 0, (byte)(i * 3), (byte)(200 - i), 3 })]);
        yield return ("exclusion-index-sides", [.. Enumerable.Range(0, 40).SelectMany(static i => new byte[] { (byte)((i * 5) | (i & 1)), (byte)(i / 2 * 4), 20, (byte)(i % 5 * 4) })]);
        yield return ("exclusion-index-empty", [.. Enumerable.Range(0, 30).SelectMany(static i => new byte[] { (byte)i, (byte)(i * 7), (byte)(i % 3), 0 })]);
        yield return ("exclusion-index-large", [.. Enumerable.Range(0, 30).SelectMany(static i => new byte[] { (byte)(i * 11), (byte)(i * 13), (byte)(i * 17), (byte)(i * 19) })]);
        yield return ("exclusion-index-few", [0, 0, 40, 40, 101, 8, 40, 40]);
    }
}
