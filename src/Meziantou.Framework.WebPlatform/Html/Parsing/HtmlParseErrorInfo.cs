namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>A parse error whose position is computed only when requested.</summary>
internal readonly struct HtmlParseErrorInfo(string code, string input, int offset)
{
    public string Code => code;

    public HtmlParseError ToParseError(HtmlParseErrorLocator locator)
    {
        var (line, column) = locator.GetPosition(input, offset);
        return new HtmlParseError(code, offset, line, column);
    }
}
