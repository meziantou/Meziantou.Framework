namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Counts the work of one operation of the decoder, such as undoing the transforms of an image, and charges to the
/// <see cref="WorkBudget"/> of the input only what is beyond an amount that the operation may use: the one that the files of
/// encoders need, in proportion to the samples.
/// </summary>
/// <param name="work">The budget of the input.</param>
/// <param name="freeUnits">The units that are not charged.</param>
internal sealed class JpegXlWorkMeter(WorkBudget work, long freeUnits)
{
    private long _freeUnits = freeUnits;

    /// <summary>Counts work, before it is done.</summary>
    /// <exception cref="ImageResourceLimitException">The input asks for more work than its budget.</exception>
    public void Charge(long units)
    {
        if (units <= _freeUnits)
        {
            _freeUnits -= units;
            return;
        }

        work.Charge(units - _freeUnits);
        _freeUnits = 0;
    }
}
