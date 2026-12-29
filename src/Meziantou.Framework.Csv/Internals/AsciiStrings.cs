namespace Meziantou.Framework.Csv.Internals;

/// <summary>The strings of one ASCII character, which are frequent values (flags, digits, spaces): they are not allocated for each value.</summary>
internal static class AsciiStrings
{
    private static readonly string[] Values = CreateValues();

    /// <summary>Gets the string of an ASCII character.</summary>
    public static string Get(int character) => Values[character];

    private static string[] CreateValues()
    {
        var result = new string[128];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = ((char)i).ToString();
        }

        return result;
    }
}
