using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// What the long searches of a pass of a lookup passed over, in one direction: a search for the same thing that comes to
/// a glyph another one passed over goes on where that one stopped, rather than over the same glyphs again.
/// </summary>
/// <remarks>
/// <para>
/// A lookup can start at the glyphs its sequences also pass over (a run of zero width joiners, of soft hyphens, of
/// marks): from each of them, the search of the next glyph of a sequence goes to the end of the run, which would make a
/// text quadratic with an ordinary font.
/// </para>
/// <para>
/// <b>Positions.</b> A search goes toward the smaller positions: the position of a glyph is its index for a search that
/// goes backward, and its distance from the end of the glyphs for a search that goes forward, so that the glyphs a change
/// moves keep their positions on the side where the search is still true.
/// </para>
/// <para>
/// <b>Changes.</b> A glyph the lookup changes may no longer be passed over: a search is true again from the changed glyph
/// on only. The changes are kept as the smallest changed position since each moment, which only the changes no smaller
/// one follows decide.
/// </para>
/// </remarks>
internal sealed class PassedOverGlyphs
{
    /// <summary>The glyphs a search passes over before it is remembered: ordinary text never gets there.</summary>
    public const int LongSearch = 16;

    /// <summary>
    /// The searches that are remembered. A pass has one per value its rules look for beyond a long run, so an ordinary font
    /// has far fewer; beyond, they are forgotten, and the glyphs passed over again are charged as any other.
    /// </summary>
    private const int MaxSearches = 1 << 14;

    private const int MaxKeptCapacity = 1 << 10;

    private Dictionary<Search, Result>? _results;
    private List<(int Time, int Position)>? _changes;
    private int _time;

    /// <summary>Forgets the searches: another lookup is applied, or the glyphs changed in a way that is not known.</summary>
    public void Clear()
    {
        if (_results is not { Count: > 0 })
            return;

        _time = 0;

        // The applier lives as long as a cache: it does not keep the memory of an unusual text.
        if (_results.Count > MaxKeptCapacity)
        {
            _results = null;
        }
        else
        {
            _results.Clear();
        }

        if (_changes is { Capacity: > MaxKeptCapacity })
        {
            _changes = null;
        }
        else
        {
            _changes?.Clear();
        }
    }

    /// <summary>Records that the glyph at a position changed, or the glyphs from it on up to some larger position.</summary>
    public void Change(int position)
    {
        if (_results is not { Count: > 0 })
            return;

        _time++;
        _changes ??= [];
        while (_changes.Count > 0 && _changes[^1].Position >= position)
        {
            _changes.RemoveAt(_changes.Count - 1);
        }

        _changes.Add((_time, position));
    }

    /// <summary>Finds where a search that came to a glyph stops.</summary>
    /// <param name="search">What is looked for.</param>
    /// <param name="position">The position of the glyph the search came to.</param>
    /// <param name="stop">
    /// When the method returns <see langword="true"/>, the position of the glyph the search stops at: every glyph between the
    /// two is passed over. Otherwise the position at which to ask again, or -2 when there is none.
    /// </param>
    public bool TryGetStop(in Search search, int position, out int stop)
    {
        stop = -2;
        if (_results is null || !_results.TryGetValue(search, out var result))
            return false;

        var start = GetStart(result);
        if (start <= result.Stop)
            return false;

        if (position > start)
        {
            stop = start;
            return false;
        }

        if (position <= result.Stop)
            return false;

        stop = result.Stop;
        return true;
    }

    /// <summary>Remembers a search.</summary>
    /// <param name="search">What was looked for.</param>
    /// <param name="start">The position of the glyph the search started from.</param>
    /// <param name="stop">The position of the glyph it stopped at.</param>
    public void Add(in Search search, int start, int stop)
    {
        _results ??= [];
        if (_results.TryGetValue(search, out var result))
        {
            // A search that started inside the last one says nothing more.
            if (start <= GetStart(result) && start > result.Stop)
                return;
        }
        else if (_results.Count >= MaxSearches)
        {
            _results.Clear();
        }

        _results[search] = new Result(start, stop, _time);
    }

    /// <summary>Gets the largest position from which a result is true: the one the search started from, or the smallest one changed since.</summary>
    private int GetStart(in Result result)
    {
        if (_changes is null)
            return result.Start;

        // The positions increase with the time: the first change after the search is the smallest one.
        var changes = CollectionsMarshal.AsSpan(_changes);
        int low = 0, high = changes.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (changes[middle].Time > result.Time)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low < changes.Length ? Math.Min(result.Start, changes[low].Position) : result.Start;
    }

    /// <summary>What a search looks for, and what decides the glyphs it passes over.</summary>
    /// <param name="Value">The value of the glyph.</param>
    /// <param name="ValuesBase">The class definition, or the table the coverage offsets are from.</param>
    /// <param name="Kind">How the value describes the glyph; <see langword="null"/> for any glyph that is not passed over.</param>
    /// <param name="IsContext">Whether the glyph is around the sequence, or one of it.</param>
    /// <param name="Flag">The flag of the lookup.</param>
    /// <param name="MarkSet">The mark filtering set of the lookup.</param>
    /// <param name="Syllable">The syllable the lookup works in, or -1.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Search(int Value, int ValuesBase, LayoutMatchKind? Kind, bool IsContext, int Flag, int MarkSet, int Syllable);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Result(int Start, int Stop, int Time);
}
