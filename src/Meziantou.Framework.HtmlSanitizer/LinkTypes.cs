using System.Text;

namespace Meziantou.Framework.Sanitizers;

// The keywords of the rel attribute of the links, which decide whether the page that a link opens gets window.opener
// (https://html.spec.whatwg.org/multipage/links.html#get-an-element's-noopener). This file is also compiled into
// Meziantou.Framework.Markdown, which gives the same keywords to the links whose target comes from generic attributes.
internal static class LinkTypes
{
    // The keywords of a rel value are separated by ASCII whitespace (https://html.spec.whatwg.org/multipage/links.html#linkTypes)
    private const string AsciiWhitespace = "\t\n\f\r ";

    // The keywords are compared ASCII case-insensitively. The value is kept as it is when it is already safe, otherwise the
    // opener keywords are removed and the missing keywords are added after the other ones.
    public static string GetSafeValue(string value, bool addNoOpener, bool addNoReferrer)
    {
        var hasOpener = false;
        var hasNoOpener = false;
        var hasNoReferrer = false;
        foreach (var range in value.AsSpan().SplitAny(AsciiWhitespace))
        {
            var keyword = value.AsSpan(range);
            hasOpener |= Ascii.EqualsIgnoreCase(keyword, "opener");
            hasNoOpener |= Ascii.EqualsIgnoreCase(keyword, "noopener");
            hasNoReferrer |= Ascii.EqualsIgnoreCase(keyword, "noreferrer");
        }

        if (!hasOpener && (!addNoOpener || hasNoOpener) && (!addNoReferrer || hasNoReferrer))
            return value;

        var builder = new StringBuilder(value.Length + " noopener noreferrer".Length);
        foreach (var range in value.AsSpan().SplitAny(AsciiWhitespace))
        {
            var keyword = value.AsSpan(range);
            if (keyword.IsEmpty || Ascii.EqualsIgnoreCase(keyword, "opener"))
                continue;

            AppendKeyword(builder, keyword);
        }

        if (addNoOpener && !hasNoOpener)
        {
            AppendKeyword(builder, "noopener");
        }

        if (addNoReferrer && !hasNoReferrer)
        {
            AppendKeyword(builder, "noreferrer");
        }

        return builder.ToString();

        static void AppendKeyword(StringBuilder builder, ReadOnlySpan<char> keyword)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(keyword);
        }
    }
}
