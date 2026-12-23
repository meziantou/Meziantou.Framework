namespace Meziantou.Framework;

/// <summary>Provides methods for properly escaping and quoting command-line arguments for Windows applications.</summary>
/// <remarks>
/// The implementation is based on the article: <see href="https://blogs.msdn.microsoft.com/twistylittlepassagesallalike/2011/04/23/everyone-quotes-command-line-arguments-the-wrong-way/">Everyone quotes command line arguments the wrong way</see>.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.CommandLineTests/CommandLineBuilderTests.cs" ref:region="CommandLineBuilder_Example" ref:dedent="true">
/// // Quote a single argument for standard Windows applications
/// var arg = CommandLineBuilder.WindowsQuotedArgument(@"path with spaces\file.txt");
/// Assert.Equal(@"""path with spaces\file.txt""", arg);
///
/// // Quote multiple arguments
/// var args = CommandLineBuilder.WindowsQuotedArguments("arg1", "path with spaces", "normal");
/// Assert.Equal(@"arg1 ""path with spaces"" normal", args);
///
/// // Quote for the command line of cmd.exe /c (escapes special characters like &amp;, |, ^, etc.)
/// var cmdArg = CommandLineBuilder.WindowsCmdArgument(@"malicious argument"" &amp; whoami");
/// Assert.Equal(@"^""malicious argument\^"" ^&amp; whoami^""", cmdArg);
/// </code>
/// </example>
#if CommandLineBuilder_PUBLIC
public
#else
internal
#endif
static class CommandLineBuilder
{
    private static readonly char[] ReservedCharacters = [' ', '\t', '\n', '\v', '"'];
    private static readonly char[] CmdReservedCharacters = ['(', ')', '%', '!', '^', '"', '<', '>', '&', '|'];
    private static readonly char[] AllReservedCharacters = [.. ReservedCharacters, .. CmdReservedCharacters];

    // cmd.exe ends the command at a line feed or a null character and removes the carriage returns, even after a ^
    private static readonly char[] CmdUnsupportedCharacters = ['\0', '\n', '\r'];

    // cmd.exe also reads Ctrl+Z as a line feed in a batch file
    private static readonly char[] BatchFileUnsupportedCharacters = [.. CmdUnsupportedCharacters, '\u001A'];

    private static void EscapeArgument(string value, StringBuilder sb)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var numberBackslashes = 0;

            while (i < value.Length && value[i] == '\\')
            {
                i++;
                numberBackslashes++;
            }

            if (i == value.Length)
            {
                sb.Append('\\', numberBackslashes * 2);
                break;
            }

            var c = value[i];
            if (c == '"')
            {
                sb.Append('\\', (numberBackslashes * 2) + 1);
                sb.Append(c);
            }
            else
            {
                sb.Append('\\', numberBackslashes);
                sb.Append(c);
            }
        }
    }

    /// <summary>Quotes and escapes a command-line argument for standard Windows applications.</summary>
    /// <param name="value">The argument value to quote and escape.</param>
    /// <returns>The quoted and escaped argument string, or <see langword="null"/> if <paramref name="value"/> is <see langword="null"/>.</returns>
    [return: NotNullIfNotNull(parameterName: nameof(value))]
    public static string? WindowsQuotedArgument(string? value)
    {
        if (value is null)
            return null;

        var sb = new StringBuilder();
        if (value.Length > 0 && value.IndexOfAny(ReservedCharacters) < 0)
            return value;

        sb.Append('"');
        EscapeArgument(value, sb);

        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Quotes and escapes multiple command-line arguments for standard Windows applications and joins them with spaces.</summary>
    /// <param name="values">The argument values to quote and escape.</param>
    /// <returns>A string containing all quoted and escaped arguments joined with spaces.</returns>
    public static string WindowsQuotedArguments(params string[] values)
    {
        return string.Join(' ', values.Select(WindowsQuotedArgument));
    }

    /// <summary>Quotes and escapes a command-line argument for the command line of <c>cmd.exe /c</c>, handling special characters like (, ), %, !, ^, ", &lt;, &gt;, &amp;, and |.</summary>
    /// <param name="value">The argument value to quote and escape.</param>
    /// <returns>The quoted and escaped argument string, or <see langword="null"/> if <paramref name="value"/> is <see langword="null"/>.</returns>
    /// <remarks>
    /// <para>The result is not valid in a batch file, where <c>%</c> is escaped differently: use <see cref="WindowsBatchFileArgument(string?)"/>.</para>
    /// <para>Do not use this method for the path of the program: <c>cmd.exe</c> ends it at the first space that is not between plain quotes, and this method writes <c>^"</c>.</para>
    /// <para>Delayed expansion (<c>cmd.exe /v:on</c>) is not supported: <c>cmd.exe</c> expands the <c>!</c> of the argument. The command extensions, enabled by default, are required.</para>
    /// <para>When the command is itself a <c>.bat</c> or <c>.cmd</c> file, <c>cmd.exe</c> reads the argument a second time where the file uses it (<c>%1</c>, <c>%*</c>). This method escapes the argument for the first read only.</para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains a line feed, a carriage return or a null character, which <c>cmd.exe</c> cannot escape.</exception>
    [return: NotNullIfNotNull(parameterName: nameof(value))]
    public static string? WindowsCmdArgument(string? value)
    {
        // "%%" is not an escaped "%" on the command line: cmd.exe keeps the first "%", then replaces "%cd:~,%", an empty
        // substring of a variable that always exists, with nothing.
        return EscapeCmdArgument(value, "%%cd:~,%", CmdUnsupportedCharacters);
    }

    /// <summary>Quotes and escapes multiple command-line arguments for the command line of <c>cmd.exe /c</c> and joins them with spaces.</summary>
    /// <param name="values">The argument values to quote and escape.</param>
    /// <returns>A string containing all quoted and escaped arguments joined with spaces.</returns>
    /// <remarks>The limitations of <see cref="WindowsCmdArgument(string?)"/> apply. In a batch file, use <see cref="WindowsBatchFileArguments(string[])"/>.</remarks>
    /// <exception cref="ArgumentException">A value contains a line feed, a carriage return or a null character, which <c>cmd.exe</c> cannot escape.</exception>
    public static string WindowsCmdArguments(params string[] values)
    {
        return string.Join(' ', values.Select(WindowsCmdArgument));
    }

    /// <summary>Quotes and escapes a command-line argument for a command written in a batch file (<c>.bat</c> or <c>.cmd</c>), handling special characters like (, ), %, !, ^, ", &lt;, &gt;, &amp;, and |.</summary>
    /// <param name="value">The argument value to quote and escape.</param>
    /// <returns>The quoted and escaped argument string, or <see langword="null"/> if <paramref name="value"/> is <see langword="null"/>.</returns>
    /// <remarks>
    /// <para>The result is not valid on the command line of <c>cmd.exe /c</c>, where <c>%</c> is escaped differently: use <see cref="WindowsCmdArgument(string?)"/>.</para>
    /// <para>Do not use this method for the path of the program: <c>cmd.exe</c> ends it at the first space that is not between plain quotes, and this method writes <c>^"</c>.</para>
    /// <para>Write the batch file with an encoding that supports all the characters of the argument, such as UTF-8 with <c>chcp 65001</c>. The encodings of the other code pages can replace a character with a quote that is not escaped.</para>
    /// <para>Delayed expansion (<c>setlocal EnableDelayedExpansion</c>) is not supported: <c>cmd.exe</c> expands or removes the <c>!</c> of the argument.</para>
    /// <para><c>cmd.exe</c> reads the argument a second time when the command starts with <c>call</c>, or is itself a <c>.bat</c> or <c>.cmd</c> file that uses the argument (<c>%1</c>, <c>%*</c>). This method escapes the argument for the first read only.</para>
    /// <para>In the body of a <c>for</c> loop, <c>cmd.exe</c> replaces the text of the argument that looks like the variable of the loop, such as <c>%a</c>.</para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains a line feed, a carriage return, a null character or a Ctrl+Z character (<c>U+001A</c>), which <c>cmd.exe</c> cannot escape.</exception>
    [return: NotNullIfNotNull(parameterName: nameof(value))]
    public static string? WindowsBatchFileArgument(string? value)
    {
        return EscapeCmdArgument(value, "%%", BatchFileUnsupportedCharacters);
    }

    /// <summary>Quotes and escapes multiple command-line arguments for a command written in a batch file (<c>.bat</c> or <c>.cmd</c>) and joins them with spaces.</summary>
    /// <param name="values">The argument values to quote and escape.</param>
    /// <returns>A string containing all quoted and escaped arguments joined with spaces.</returns>
    /// <remarks>The limitations of <see cref="WindowsBatchFileArgument(string?)"/> apply. On the command line of <c>cmd.exe /c</c>, use <see cref="WindowsCmdArguments(string[])"/>.</remarks>
    /// <exception cref="ArgumentException">A value contains a line feed, a carriage return, a null character or a Ctrl+Z character (<c>U+001A</c>), which <c>cmd.exe</c> cannot escape.</exception>
    public static string WindowsBatchFileArguments(params string[] values)
    {
        return string.Join(' ', values.Select(WindowsBatchFileArgument));
    }

    [return: NotNullIfNotNull(parameterName: nameof(value))]
    private static string? EscapeCmdArgument(string? value, string escapedPercent, char[] unsupportedCharacters)
    {
        if (value is null)
            return null;

        var unsupportedIndex = value.IndexOfAny(unsupportedCharacters);
        if (unsupportedIndex >= 0)
            throw new ArgumentException($"The value contains the character U+{(int)value[unsupportedIndex]:X4} at index {unsupportedIndex}, which cmd.exe cannot escape", nameof(value));

        if (value.Length > 0 && value.IndexOfAny(AllReservedCharacters) < 0)
            return value;

        var quoted = new StringBuilder();
        quoted.Append('"');
        EscapeArgument(value, quoted);
        quoted.Append('"');

        var sb = new StringBuilder();
        foreach (var c in quoted.ToString())
        {
            // cmd.exe expands the variables before it reads the ^, so ^ does not escape %
            if (c is '%')
            {
                sb.Append(escapedPercent);
                continue;
            }

            if (CmdReservedCharacters.Contains(c))
            {
                sb.Append('^');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}
