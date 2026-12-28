namespace Meziantou.Framework;

internal static class TimeZoneIdentifier
{
    /// <summary>Replaces the consecutive slashes inside an identifier with a single one.</summary>
    /// <remarks>
    /// Where the time zones are files, <see cref="TimeZoneInfo"/> finds <c>America///New_York</c> too, and keeps a time zone for each
    /// spelling until the process ends. The spellings that only differ by case share one.
    /// </remarks>
    public static string Normalize(string id)
    {
        if (id.IndexOf("//", StringComparison.Ordinal) < 0)
            return id;

        var builder = new StringBuilder(id.Length);
        foreach (var c in id)
        {
            if (c is not '/' || builder.Length is 0 || builder[builder.Length - 1] is not '/')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
