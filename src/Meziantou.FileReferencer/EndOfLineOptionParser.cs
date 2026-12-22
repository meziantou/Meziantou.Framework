namespace Meziantou.FileReferencer;

internal static class EndOfLineOptionParser
{
    public const string ExpectedValues = "'as-is', 'auto', 'cr', 'lf', or 'crlf'";

    /// <summary>Parses the value of the <c>--end-of-line</c> option of the command line, or of the <c>eol</c> option of a reference.</summary>
    public static bool TryParse(string value, out EndOfLineOption result)
    {
        EndOfLineOption? option = value switch
        {
            _ when IsValue("as-is") || IsValue("asis") => EndOfLineOption.AsIs,
            _ when IsValue("auto") => EndOfLineOption.Auto,
            _ when IsValue("cr") => EndOfLineOption.Cr,
            _ when IsValue("lf") => EndOfLineOption.Lf,
            _ when IsValue("crlf") => EndOfLineOption.CrLf,
            _ => null,
        };

        result = option.GetValueOrDefault();
        return option is not null;

        bool IsValue(string name) => string.Equals(value, name, StringComparison.OrdinalIgnoreCase);
    }
}
