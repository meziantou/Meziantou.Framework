using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The reference picture lists <c>RefPicList0</c> and <c>RefPicList1</c> of a slice (Rec. ITU-T H.265, clause 8.3.4
/// "Decoding process for reference picture lists construction"). The pictures are held by the decoded picture buffer for
/// as long as the picture of the slice is being decoded.
/// </summary>
internal sealed class HevcReferencePictureLists
{
    // The entries of the first list, then the ones of the second list
    private readonly Entry[] _entries;
    private readonly int _countL0;
    private int _added;

    /// <summary>Creates lists of <c>num_ref_idx_l0_active_minus1 + 1</c> and <c>num_ref_idx_l1_active_minus1 + 1</c> entries, or 0 for a list that the slice does not have.</summary>
    public HevcReferencePictureLists(int countL0, int countL1)
    {
        _entries = new Entry[countL0 + countL1];
        _countL0 = countL0;
    }

    /// <summary>Gets the approximate number of bytes that the lists take: the object, and its array.</summary>
    public int RetainedBytes => 72 + (16 * _entries.Length);

    /// <summary>
    /// Gets <c>NoBackwardPredFlag</c> (clause 8.5.3.2.9): whether no reference picture of the slice follows the picture of the
    /// slice in output order.
    /// </summary>
    public bool NoBackwardPredFlag { get; private set; }

    /// <summary>Gets or sets the picture that the temporal motion vector prediction of the slice reads: <c>ColPic</c>; or <see langword="null"/> when the slice has none.</summary>
    public HevcPicture? CollocatedPicture { get; set; }

    /// <summary>Gets the number of entries of a list: <c>num_ref_idx_lX_active_minus1 + 1</c>.</summary>
    public int GetCount(int list) => list is 0 ? _countL0 : _entries.Length - _countL0;

    public HevcPicture GetPicture(int list, int refIdx) => _entries[(list * _countL0) + refIdx].Picture;

    /// <summary>Gets the picture order count of a reference picture, which identifies it among the pictures of the decoded picture buffer.</summary>
    public int GetPoc(int list, int refIdx) => _entries[(list * _countL0) + refIdx].Poc;

    /// <summary>Gets whether a reference picture is marked as "used for long-term reference" for the picture of the slice.</summary>
    public bool IsLongTerm(int list, int refIdx) => _entries[(list * _countL0) + refIdx].IsLongTerm;

    /// <summary>Adds the next entry: the ones of the first list, then the ones of the second list.</summary>
    public void Add(HevcPicture picture, bool isLongTerm) => _entries[_added++] = new Entry(picture, picture.PicOrderCntVal, isLongTerm);

    /// <summary>Returns whether complete lists have the same entries and the same collocated picture: the slices of a picture often do, and share one object.</summary>
    public bool HasSameEntries(HevcReferencePictureLists other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_countL0 != other._countL0 || _entries.Length != other._entries.Length || !ReferenceEquals(CollocatedPicture, other.CollocatedPicture))
            return false;

        for (var i = 0; i < _entries.Length; i++)
        {
            if (!ReferenceEquals(_entries[i].Picture, other._entries[i].Picture) || _entries[i].IsLongTerm != other._entries[i].IsLongTerm)
                return false;
        }

        return true;
    }

    /// <summary>Derives the values that depend on every entry, once the lists are constructed.</summary>
    public void Complete(int picOrderCntVal)
    {
        var noBackwardPred = true;
        foreach (var entry in _entries)
        {
            noBackwardPred &= entry.Poc <= picOrderCntVal;
        }

        NoBackwardPredFlag = noBackwardPred;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Entry(HevcPicture Picture, int Poc, bool IsLongTerm);
}
