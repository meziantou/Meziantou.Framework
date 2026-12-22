namespace Meziantou.Framework.Json;

/// <summary>Controls how a JSONPath expression is parsed.</summary>
public sealed class JsonPathParseOptions
{
    /// <summary>Gets or sets the functions that the filters can call. The default is <see cref="JsonPathFunctionRegistry.Default"/>.</summary>
    public JsonPathFunctionRegistry Functions
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = JsonPathFunctionRegistry.Default;

    /// <summary>
    /// Gets or sets whether an expression is rejected when a pattern written in it, as the second argument of <c>match()</c>
    /// or <c>search()</c>, is not a regular expression that the library can evaluate. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The patterns are I-Regexp (RFC 9485), which has fewer features than the .NET regular expressions: <c>\d</c>, <c>\w</c>
    /// and <c>\s</c> do not exist. RFC 9535 accepts a query with an invalid pattern, which matches nothing. The patterns read
    /// from the document are not known when the expression is parsed, so they are not validated.
    /// </remarks>
    public bool ValidatePatterns { get; set; }
}
