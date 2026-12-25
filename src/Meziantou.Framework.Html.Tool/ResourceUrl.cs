using System.Runtime.InteropServices;

namespace Meziantou.Framework.Html.Tool;

/// <summary>The parts of the text of a URL. The query and the fragment start with their separator, or are empty.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ResourceUrl(string Path, string Query, string Fragment)
{
    public static ResourceUrl Parse(string value)
    {
        value = value.Trim([' ', '\t', '\n', '\f', '\r']);
        var fragmentIndex = value.IndexOf('#', StringComparison.Ordinal);
        var fragment = fragmentIndex < 0 ? "" : value[fragmentIndex..];
        var pathAndQuery = fragmentIndex < 0 ? value : value[..fragmentIndex];
        var queryIndex = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        return queryIndex < 0 ? new(pathAndQuery, "", fragment) : new(pathAndQuery[..queryIndex], pathAndQuery[queryIndex..], fragment);
    }

    /// <summary>Sets the <c>v</c> parameter of the query.</summary>
    public ResourceUrl WithVersion(string version)
    {
        if (Query is "" or "?")
            return this with { Query = "?v=" + version };

        var index = Query.StartsWith("?v=", StringComparison.Ordinal) ? 0 : Query.IndexOf("&v=", StringComparison.Ordinal);
        if (index < 0)
            return this with { Query = Query + "&v=" + version };

        var endIndex = Query.IndexOf('&', index + 1, StringComparison.Ordinal);
        return this with { Query = Query[..(index + 1)] + "v=" + version + (endIndex < 0 ? "" : Query[endIndex..]) };
    }

    public override string ToString() => Path + Query + Fragment;
}
