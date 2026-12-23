namespace Meziantou.Framework.Bencode.Fuzz;

/// <summary>
/// Chooses the reads that are canceled, from an option byte: 0 cancels none, any other value cancels some of them, in a sequence
/// that depends on the value. It never cancels two reads in a row, so a caller that reads again makes progress.
/// </summary>
internal sealed class ReadCanceler(byte seed)
{
    private uint _state = (seed * 2654435761u) | 1;
    private bool _wasCanceled;

    public ReadCancellation Next()
    {
        if (seed is 0 || _wasCanceled)
        {
            _wasCanceled = false;
            return ReadCancellation.None;
        }

        _state ^= _state << 13;
        _state ^= _state >> 17;
        _state ^= _state << 5;
        var result = (ReadCancellation)((_state >> 8) % 3);
        _wasCanceled = result is not ReadCancellation.None;
        return result;
    }
}
