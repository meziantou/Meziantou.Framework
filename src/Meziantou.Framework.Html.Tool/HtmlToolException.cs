namespace Meziantou.Framework.Html.Tool;

/// <summary>An error of a file or of an option, whose message is displayed to the user.</summary>
internal sealed class HtmlToolException : Exception
{
    public HtmlToolException()
    {
    }

    public HtmlToolException(string message)
        : base(message)
    {
    }

    public HtmlToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
