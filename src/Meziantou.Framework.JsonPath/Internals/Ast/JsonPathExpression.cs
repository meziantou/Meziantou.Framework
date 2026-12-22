namespace Meziantou.Framework.Json.Internals;

/// <summary>Root AST node for a parsed JSONPath query: $ followed by zero or more segments.</summary>
internal sealed class JsonPathExpression
{
    private bool _isSingularQueryCreated;

    public JsonPathExpression(Segment[] segments)
    {
        Segments = segments;
    }

    public Segment[] Segments { get; }

    /// <summary>Gets the query as a path of names and indexes, or <see langword="null"/> when it is not one.</summary>
    /// <remarks>It is created on first use. Creating it twice is harmless, so no lock is needed.</remarks>
    public SingularQuery? SingularQuery
    {
        get
        {
            if (!Volatile.Read(ref _isSingularQueryCreated))
            {
                field = SingularQuery.FromSegments(isRelative: false, Segments);
                Volatile.Write(ref _isSingularQueryCreated, value: true);
            }

            return field;
        }
    }
}
