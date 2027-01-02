namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Finds the matches around the position in the sorted suffixes of the block: the longest ones are the closest.</summary>
internal sealed class ZpaqSuffixMatchFinder : ZpaqLz77MatchFinder
{
    // A longer match is close to the longest one
    private const int GoodLength = 255;
    private const int SearchLength = 127;

    private readonly byte[] _data;
    private readonly int _length;
    private readonly int _minLength;
    private readonly int[] _suffixes;

    // The index of each position in the suffixes
    private readonly int[] _indexes;

    public ZpaqSuffixMatchFinder(byte[] data, int length, int minLength)
    {
        _data = data;
        _length = length;
        _minLength = minLength;
        _suffixes = ZpaqSuffixArray.Create(data.AsSpan(0, length));
        _indexes = new int[_suffixes.Length];
        for (var i = 0; i < _suffixes.Length; i++)
        {
            _indexes[_suffixes[i]] = i;
        }
    }

    public override ZpaqLz77Match Find(int position, bool hasLiterals)
    {
        var best = default(ZpaqLz77Match);
        var bestEnd = _minLength - 1;
        var bestScore = 0;

        // A match that starts at the next byte is searched too, when there is one at this position
        for (var skip = 0; skip <= 1 && position + skip < _length; skip++)
        {
            Search(position, skip, -1, hasLiterals, ref best, ref bestEnd, ref bestScore);
            Search(position, skip, 1, hasLiterals, ref best, ref bestEnd, ref bestScore);
            if (bestScore <= 0 || bestEnd < _minLength)
                break;
        }

        return best;
    }

    private void Search(int position, int skip, int direction, bool hasLiterals, ref ZpaqLz77Match best, ref int bestEnd, ref int bestScore)
    {
        var data = _data.AsSpan(0, _length);
        var index = _indexes[position + skip];
        for (var i = 1; i <= SearchLength; i++)
        {
            index += direction;
            if ((uint)index >= (uint)_suffixes.Length)
                break;

            var candidate = _suffixes[index] - skip;
            if (candidate < 0 || candidate >= position)
                continue;

            var end = skip + GetMatchLength(data, position + skip, candidate + skip);
            var literals = skip > 0 && data[candidate] != data[position] ? 1 : 0;
            var score = ((end - literals) * 8) - GetBitLength(position - candidate) - (!hasLiterals && literals > 0 ? 4 : 0) - 11;
            if (skip > 0)
            {
                score = score * 5 / 8;
            }

            if (score > bestScore)
            {
                best = new(end - literals, position - candidate, literals);
                bestEnd = end;
                bestScore = score;
            }

            if (end < bestEnd || end < _minLength || end > GoodLength)
                break;
        }
    }

    public override void Advance(int position, int length)
    {
    }
}
