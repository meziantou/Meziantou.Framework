namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The result of a step of <see cref="DeflateInflater"/>.</summary>
internal enum InflateStatus
{
    /// <summary>The final block ended.</summary>
    Done,

    /// <summary>The input ended between two steps of the data (a block header, a code and its extra bits).</summary>
    NeedMoreData,

    /// <summary>The output is full.</summary>
    DestinationTooSmall,

    /// <summary>The data is invalid.</summary>
    InvalidData,
}
