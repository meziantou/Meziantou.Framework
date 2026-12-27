namespace Meziantou.Framework.Geo.Internals;

/// <summary>The number of bytes that can be read from one or several streams.</summary>
internal sealed class LengthBudget(long maxLength, string errorMessage)
{
    private long _length;

    /// <summary>Counts the bytes that are read.</summary>
    /// <exception cref="FormatException">More bytes than the limit are read.</exception>
    public void Add(int count)
    {
        _length += count;
        if (_length > maxLength)
            throw new FormatException(errorMessage);
    }
}
