namespace Meziantou.Framework.DiffEngine;

/// <summary>An argument of a diff tool, quoted differently for an executable and for a batch file.</summary>
/// <param name="Option">The text written as is, before the value: an option (<c>--diff</c>), or the start of one (<c>/left:</c>).</param>
/// <param name="Value">The value to quote, such as a path, or <see langword="null"/> when the argument is only an option.</param>
internal readonly record struct LaunchArgument(string Option, string? Value)
{
    public static LaunchArgument FromOption(string option) => new(option, Value: null);
    public static LaunchArgument FromValue(string value) => new(Option: "", value);

    /// <summary>Writes the argument with the rules <see cref="System.Diagnostics.ProcessStartInfo.Arguments"/> is parsed with on every platform.</summary>
    public string ToCommandLine()
    {
        if (Value is null)
            return Option;

        // A quote is legal in a file name on Linux and macOS, and an unescaped one would end the argument early and turn
        // the rest of the path into extra arguments for the diff tool.
        var quotedValue = CommandLineBuilder.WindowsQuotedArgument(Value);

        // The tools that expect /option:"value" read the command line themselves, and take a value that starts with
        // '-' or '/' as another option when it is not quoted.
        return Option.Length is 0 ? quotedValue : Option + EnsureQuoted(quotedValue, quote: "\"");
    }

    /// <summary>Writes the argument for a batch file started by <c>cmd.exe /c</c>.</summary>
    /// <remarks>
    /// The batch file gives its arguments to the tool with <c>%*</c> or <c>%1</c>, and <c>cmd.exe</c> reads them a second
    /// time there, without the <c>^</c>. The value is always between quotes, which protect <c>&amp;</c> in <c>%*</c> and
    /// keep the characters that separate the arguments of a batch file (<c>,</c>, <c>;</c> and <c>=</c>) in <c>%1</c>.
    /// </remarks>
    /// <exception cref="ArgumentException">The value contains a character that a batch file cannot receive.</exception>
    public string ToBatchFileCommandLine()
    {
        return Value is null ? Option : Option + QuoteForBatchFile(Value);
    }

    private static string QuoteForBatchFile(string value)
    {
        // The second time, a quote of the value would end the quoted text, and cmd.exe would interpret what follows.
        // A file name cannot contain a quote on Windows.
        if (value.Contains('"', StringComparison.Ordinal))
            throw new ArgumentException($"The value contains a quote, which a batch file cannot receive: {value}", nameof(value));

        return EnsureQuoted(CommandLineBuilder.WindowsCmdArgument(value), quote: "^\"");
    }

    private static string EnsureQuoted(string value, string quote)
    {
        if (value.StartsWith(quote, StringComparison.Ordinal))
            return value;

        // CommandLineBuilder returns the value unchanged when it does not need quotes. The backslashes before the
        // closing quote must be doubled, or the last one would escape it.
        var trailingBackslashes = value.Length - value.AsSpan().TrimEnd('\\').Length;
        return quote + value + new string('\\', trailingBackslashes) + quote;
    }
}
