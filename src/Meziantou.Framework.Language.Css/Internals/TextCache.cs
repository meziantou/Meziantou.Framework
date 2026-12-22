using System.Numerics;

namespace Meziantou.Framework.Language.Css.Internals;

/// <summary>Gives the same string for the short texts a style sheet repeats, such as its property names and its lengths.</summary>
/// <remarks>
/// Each text has a single place, which it takes from the text that was there: nothing has to be searched, and the cache never
/// grows. It belongs to a single lexer, so it needs no lock and keeps nothing alive.
/// </remarks>
internal sealed class TextCache
{
    private const int MaxTextLength = 32;

    private readonly string?[] _texts;

    /// <param name="textLength">The length of the text to read, so that reading a small one does not allocate a large cache.</param>
    public TextCache(int textLength)
    {
        _texts = new string?[(int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(textLength / 16, 8, 1024))];
    }

    public string GetString(ReadOnlySpan<char> text)
    {
        if (text.Length is 0 or > MaxTextLength)
            return text.ToString();

        var hash = (uint)text.Length;
        foreach (var c in text)
        {
            hash = (hash * 31) + c;
        }

        ref var entry = ref _texts[(hash ^ (hash >> 10)) & (uint)(_texts.Length - 1)];
        if (entry is not null && text.SequenceEqual(entry))
            return entry;

        entry = text.ToString();
        return entry;
    }
}
