namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// One step of the plan of a <see cref="SeamCarver"/>: the removal of some positions from every line, or the insertion of a
/// pixel next to some of them. It holds one mark per pixel of its input.
/// </summary>
internal sealed class SeamStep : IDisposable
{
    private readonly PooledBuffer _marks;

    /// <summary>Initializes a new instance of the <see cref="SeamStep"/> class, without any mark.</summary>
    /// <param name="scope">The scope the marks are charged to.</param>
    /// <param name="horizontal">Whether the lines are the columns of the image (horizontal seams).</param>
    /// <param name="lineCount">The number of lines.</param>
    /// <param name="inputLength">The number of positions of a line before the step.</param>
    /// <param name="outputLength">The number of positions of a line after the step: every line gets as many marks as the difference.</param>
    public SeamStep(AllocationScope scope, bool horizontal, int lineCount, int inputLength, int outputLength)
    {
        Horizontal = horizontal;
        LineCount = lineCount;
        InputLength = inputLength;
        OutputLength = outputLength;
        _marks = ResampleWeights.Rent<byte>(scope, (long)lineCount * inputLength);
    }

    /// <summary>Gets a value indicating whether the lines are the columns of the image (horizontal seams).</summary>
    public bool Horizontal { get; }

    public int LineCount { get; }

    public int InputLength { get; }

    public int OutputLength { get; }

    /// <summary>Gets a value indicating whether the step inserts pixels: some of the pixels of its output are blended.</summary>
    public bool IsInsertion => OutputLength > InputLength;

    /// <summary>Marks the pixel of a line that is the one at <paramref name="position"/> among those without a mark: the marked pixels are those the previous seams took.</summary>
    public void MarkRemaining(int line, int position)
    {
        const int BlockLength = 64;
        var marks = GetMarks(line);
        var start = 0;
        while (start + BlockLength < marks.Length)
        {
            var count = marks.Slice(start, BlockLength).Count((byte)0);
            if (count > position)
                break;

            position -= count;
            start += BlockLength;
        }

        while (marks[start] != 0 || position > 0)
        {
            position -= marks[start] == 0 ? 1 : 0;
            start++;
        }

        marks[start] = 1;
    }

    /// <summary>
    /// Gets the two positions of the input whose pixels make each pixel of the output of a line, the same one twice for a
    /// pixel that is copied. A marked pixel of an insertion is followed by a pixel blended from it and its next neighbor; at
    /// the end of a line, the blend of the pixel and the previous one comes before it, so that the edge pixel stays at the
    /// edge.
    /// </summary>
    public void GetSources(int line, Span<int> first, Span<int> second)
    {
        var marks = GetMarks(line);
        var output = 0;
        if (!IsInsertion)
        {
            for (var position = 0; position < marks.Length; position++)
            {
                if (marks[position] == 0)
                {
                    first[output] = position;
                    second[output] = position;
                    output++;
                }
            }

            return;
        }

        for (var position = 0; position < marks.Length; position++)
        {
            var isMarked = marks[position] != 0;
            if (isMarked && position + 1 == marks.Length && position > 0)
            {
                first[output] = position - 1;
                second[output] = position;
                output++;
                isMarked = false;
            }

            first[output] = position;
            second[output] = position;
            output++;
            if (isMarked)
            {
                first[output] = position;
                second[output] = Math.Min(position + 1, marks.Length - 1);
                output++;
            }
        }
    }

    /// <summary>Gets the output position of the pixel copied from an input position, the first one when it is copied twice.</summary>
    public bool TryMapPosition(int line, int position, out int result)
    {
        var marks = GetMarks(line);
        var isMarked = marks[position] != 0;
        var before = marks[..position].Length - marks[..position].Count((byte)0);
        if (!IsInsertion)
        {
            result = position - before;
            return !isMarked;
        }

        // Only the blend of the last pixel of a line comes before the pixel
        result = position + before + (isMarked && position + 1 == marks.Length && position > 0 ? 1 : 0);
        return true;
    }

    public void Dispose() => _marks.Dispose();

    private Span<byte> GetMarks(int line) => _marks.Span.Slice(line * InputLength, InputLength);
}
