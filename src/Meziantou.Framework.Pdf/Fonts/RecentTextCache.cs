using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// The values computed for the last texts: when a generation of entries is full, the previous generation is removed, so
/// that the texts used recently are kept, unlike when the whole cache is cleared. It is not thread-safe.
/// </summary>
/// <param name="generationSize">The number of entries of a generation: the cache has at most twice as many.</param>
internal sealed class RecentTextCache<TKey, TValue>(int generationSize)
    where TKey : notnull
{
    private Dictionary<TKey, TValue> _current = [];
    private Dictionary<TKey, TValue> _previous = [];

    public int Count => _current.Count + _previous.Count;

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_current.TryGetValue(key, out value))
            return true;

        // An entry used again moves to the current generation
        if (!_previous.Remove(key, out value))
            return false;

        Set(key, value);
        return true;
    }

    public void Set(TKey key, TValue value)
    {
        if (_current.Count >= generationSize && !_current.ContainsKey(key))
        {
            (_current, _previous) = (_previous, _current);
            _current.Clear();
        }

        _current[key] = value;
    }
}
