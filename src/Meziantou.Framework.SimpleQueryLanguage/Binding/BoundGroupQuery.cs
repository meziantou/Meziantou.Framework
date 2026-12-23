namespace Meziantou.Framework.SimpleQueryLanguage.Binding;

/// <summary>An AND, or an OR, of two operands or more. An operand is a term, or a group of the other kind.</summary>
internal sealed class BoundGroupQuery : BoundQuery
{
    internal BoundGroupQuery(bool isAnd, BoundQuery[] operands, int termCount)
    {
        IsAnd = isAnd;
        Operands = operands;
        TermCount = termCount;
    }

    /// <summary>Gets whether all the operands must match, rather than any of them.</summary>
    public bool IsAnd { get; }

    /// <summary>Gets the operands, in the order of the query.</summary>
    public BoundQuery[] Operands { get; }

    /// <summary>Gets the number of terms of the group, including the ones of its nested groups.</summary>
    public int TermCount { get; }
}
