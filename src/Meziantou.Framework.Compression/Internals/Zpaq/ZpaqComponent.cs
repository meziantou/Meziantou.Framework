namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The parameters and the state of a component of a context model.</summary>
internal sealed class ZpaqComponent
{
    public ZpaqComponentType Type;

    /// <summary>The first input (AVG, MIX2, MIX, ISSE, SSE).</summary>
    public int Input1;

    /// <summary>The second input (AVG, MIX2), or the number of inputs (MIX).</summary>
    public int Input2;

    /// <summary>The weight of the first input (AVG), or the learning rate (MIX2, MIX).</summary>
    public int Rate;

    /// <summary>The bits of the current byte that select the weights (MIX2, MIX).</summary>
    public int Mask;

    /// <summary>The base-2 logarithm of the number of rows of <see cref="Table"/> (ICM, ISSE).</summary>
    public int RowBits;

    /// <summary>The maximum count of an item (CM, SSE), or the position in the buffer (MATCH).</summary>
    public uint Limit;

    /// <summary>The index of the current item of a table, or the number of bits of the current byte (MATCH).</summary>
    public uint Context;

    /// <summary>The length of the match (MATCH).</summary>
    public uint MatchLength;

    /// <summary>The distance of the match (MATCH).</summary>
    public uint MatchOffset;

    /// <summary>The predicted bit (MATCH), or the index of the current row (ICM, ISSE).</summary>
    public uint Row;

    /// <summary>The predictions (CM, ICM, SSE), or the positions in the buffer by context (MATCH).</summary>
    public uint[] Predictions = [];

    /// <summary>The weights (MIX, ISSE).</summary>
    public int[] Weights = [];

    /// <summary>The weights of the first input (MIX2).</summary>
    public ushort[] Weights2 = [];

    /// <summary>The rows of bit histories (ICM, ISSE), or the buffer (MATCH).</summary>
    public byte[] Table = [];
}
