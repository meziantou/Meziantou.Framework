namespace Meziantou.Framework.Json.Internals;

internal readonly struct JsonPathToken
{
    public JsonPathToken(JsonPathTokenKind kind, int position)
    {
        Kind = kind;
        Position = position;
    }

    public JsonPathToken(JsonPathTokenKind kind, int position, string? stringValue)
    {
        Kind = kind;
        Position = position;
        StringValue = stringValue;
    }

    public JsonPathToken(JsonPathTokenKind kind, int position, double numberValue, bool isIntegerLiteral, int length)
    {
        Kind = kind;
        Position = position;
        NumberValue = numberValue;
        IsIntegerLiteral = isIntegerLiteral;
        Length = length;
    }

    public JsonPathTokenKind Kind { get; }

    public int Position { get; }

    /// <summary>Gets the value of a string literal or of an identifier.</summary>
    public string? StringValue { get; }

    public double NumberValue { get; }

    /// <summary>
    /// Gets the number of characters of a number literal. Its text is read from the input only when the parser needs
    /// it: the numbers of index and slice selectors only need their value.
    /// </summary>
    public int Length { get; }

    /// <summary>
    /// Indicates whether this number literal was lexed as a pure integer
    /// (no decimal point, no exponent, no leading negative zero).
    /// </summary>
    public bool IsIntegerLiteral { get; }
}
