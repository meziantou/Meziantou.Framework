namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The choice of the prediction of the coded block pattern of the high-pass band (ITU-T T.832 clause 8.11).</summary>
internal sealed class JpegXrPatternModel
{
    private const int ExpectedCount = 3;

    private int _setCount;
    private int _clearCount;

    /// <summary>Gets a value indicating how the next pattern is predicted: 0 from its neighbors, 1 not at all, 2 from a full pattern.</summary>
    public int State { get; private set; }

    public void Reset()
    {
        _setCount = -4;
        _clearCount = 4;
        State = 0;
    }

    /// <summary>Updates the model with the number of bits set in a pattern, scaled to 16 bits.</summary>
    public void Update(int count)
    {
        _setCount = Math.Clamp(_setCount + count - ExpectedCount, -16, 15);
        _clearCount = Math.Clamp(_clearCount + 16 - count - ExpectedCount, -16, 15);
        if (_setCount < 0)
        {
            State = _setCount < _clearCount ? 1 : 2;
        }
        else
        {
            State = _clearCount < 0 ? 2 : 0;
        }
    }
}
