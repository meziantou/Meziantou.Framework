namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Builds the runs of a line in a buffer: alternating light and dark widths, starting with a light run (possibly 0
/// wide). The buffer holds a run per sample, plus the first light run.
/// </summary>
internal ref struct RunBuilder
{
    private readonly Span<int> _runs;
    private int _count;
    private bool _dark;

    public RunBuilder(Span<int> buffer)
    {
        _runs = buffer;
        _runs[0] = 0;
        _count = 1;
    }

    /// <summary>Adds a width to the last run, after starting a new run when the color changes.</summary>
    public void Add(bool dark, int width)
    {
        if (dark != _dark)
        {
            _runs[_count++] = 0;
            _dark = dark;
        }

        _runs[_count - 1] += width;
    }

    /// <summary>Ends the last run and starts the next one, of the other color.</summary>
    public void Toggle()
    {
        _runs[_count++] = 0;
        _dark = !_dark;
    }

    /// <summary>Adds a width to the last run.</summary>
    public void Extend(int width) => _runs[_count - 1] += width;

    /// <summary>Gets the runs, in the buffer.</summary>
    public readonly ReadOnlySpan<int> Runs => _runs[.._count];

    public readonly int[] ToArray() => _runs[.._count].ToArray();

    /// <summary>
    /// Gets the runs from the positions where the color changes, from a light color before the first position, in place:
    /// the distances between them, from the start to the end. The buffer has a position more than the changes.
    /// </summary>
    public static ReadOnlySpan<int> FromChanges(Span<int> buffer, int changes, int length)
    {
        buffer[changes] = length - (changes is 0 ? 0 : buffer[changes - 1]);
        for (var i = changes - 1; i > 0; i--)
        {
            buffer[i] -= buffer[i - 1];
        }

        return buffer[..(changes + 1)];
    }
}
