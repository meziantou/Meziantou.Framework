using System.Buffers;
using System.Diagnostics;

namespace Meziantou.Framework;

/// <summary>Starts the batch files of Windows (<c>.bat</c>, <c>.cmd</c>) with arguments that cmd.exe does not interpret.</summary>
/// <remarks>
/// <para>
/// Windows runs a batch file through cmd.exe, which parses the command line again: <c>&amp;</c>, <c>|</c>, <c>&lt;</c>,
/// <c>&gt;</c> and <c>^</c> outside quotes, and <c>%variable%</c> anywhere. The quoting of <see cref="ProcessStartInfo.ArgumentList"/>
/// follows the rules of the C runtime, which cmd.exe does not know, so an argument such as <c>"&amp;calc.exe</c> runs a second
/// command ("BatBadBut", CVE-2024-24576 in Rust, CVE-2024-27980 in Node.js).
/// </para>
/// <para>
/// The process is started as <c>cmd.exe /d /e:on /v:off /s /c ""batch file" arguments"</c>, with the arguments escaped as
/// Rust's <c>std::process</c> does since its fix of CVE-2024-24576:
/// </para>
/// <list type="bullet">
/// <item><description>An argument is quoted unless it only contains ASCII letters and digits and <c>#$*+-./:?@\_</c>, so cmd.exe reads every other character inside quotes.</description></item>
/// <item><description>A quote is doubled (<c>""</c>): cmd.exe stays inside the quotes, and the C runtime reads a literal quote.</description></item>
/// <item><description>The backslashes before a quote are doubled, as the C runtime expects.</description></item>
/// <item><description><c>%</c> becomes <c>%%cd:~,%</c>: the empty substring of the <c>cd</c> variable ends the name of any variable the <c>%</c> could start.</description></item>
/// <item><description>A line break or a null character cannot be escaped: cmd.exe ends the command at a line break. They throw an <see cref="ArgumentException"/>.</description></item>
/// <item><description>The path of the batch file is quoted, and its <c>%</c> are escaped the same way. A quote (which a Windows file name cannot contain) or a line break throws an <see cref="ArgumentException"/>.</description></item>
/// </list>
/// <para>
/// <c>/d</c> skips the AutoRun commands of the registry, <c>/e:on</c> enables the command extensions that the escaping of
/// <c>%</c> needs, and <c>/v:off</c> disables the delayed expansion of <c>!variable!</c>, whatever the registry says.
/// </para>
/// <para>
/// A batch file receives each argument in <c>%1</c>, <c>%2</c>, ... (<c>%~1</c> removes the quotes), and the whole list in <c>%*</c>.
/// A program that receives <c>%*</c>, as in <c>node.exe script.js %*</c>, reads the original arguments. In <c>%~1</c>,
/// a quote stays doubled, as do the backslashes before a quote or at the end of the argument.
/// </para>
/// </remarks>
internal static class WindowsBatchFile
{
    private const string CommandPrefix = "/d /e:on /v:off /s /c \"";

    // The characters that cmd.exe does not interpret, and that do not separate the arguments of a batch file
    private static readonly SearchValues<char> UnquotedCharacters = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz#$*+-./:?@\\_");

    // A quote would end the quotes around the path
    private static readonly SearchValues<char> InvalidPathCharacters = SearchValues.Create("\"\0\r\n");

    private static readonly SearchValues<char> InvalidArgumentCharacters = SearchValues.Create("\0\r\n");

    /// <summary>Gets a value indicating whether Windows runs the file through cmd.exe.</summary>
    public static bool IsBatchFile(string fileName)
    {
        var name = NormalizePath(fileName);
        return name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Starts a batch file through cmd.exe, with its arguments escaped, instead of letting Windows start cmd.exe with the arguments as they are.</summary>
    /// <exception cref="InvalidOperationException">The batch file is started with <see cref="ProcessStartInfo.UseShellExecute"/> and arguments in <see cref="ProcessStartInfo.ArgumentList"/>.</exception>
    public static void ApplyTo(ProcessStartInfo startInfo)
    {
        if (!OperatingSystem.IsWindows() || !IsBatchFile(startInfo.FileName))
            return;

        // ShellExecute runs a batch file through cmd.exe too, but it takes a command line, not the path of cmd.exe and its
        // arguments, so the arguments cannot be escaped
        if (startInfo.UseShellExecute)
        {
            if (startInfo.ArgumentList.Count > 0)
                throw new InvalidOperationException($"The batch file '{startInfo.FileName}' cannot be started with UseShellExecute and an argument list: cmd.exe would interpret the metacharacters of the arguments. Set UseShellExecute to false.");

            return;
        }

        // A command line written in ProcessStartInfo.Arguments is not split into arguments: it is passed as is, as Process.Start does
        if (!string.IsNullOrEmpty(startInfo.Arguments))
            return;

        var arguments = GetCommandProcessorArguments(startInfo.FileName, startInfo.ArgumentList);
        startInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        startInfo.ArgumentList.Clear();
        startInfo.Arguments = arguments;
    }

    /// <summary>Gets the arguments of cmd.exe that run the batch file with the arguments.</summary>
    /// <exception cref="ArgumentException">The path of the batch file contains a quote or a line break, or an argument contains a line break or a null character.</exception>
    public static string GetCommandProcessorArguments(string batchFilePath, IEnumerable<string> arguments)
    {
        var path = NormalizePath(batchFilePath);
        if (path.IsEmpty || path.ContainsAny(InvalidPathCharacters) || path.EndsWith('\\'))
            throw new ArgumentException($"The path of the batch file '{batchFilePath}' is empty, contains a quote or a line break, or ends with '\\'.", nameof(batchFilePath));

        // cmd.exe does not interpret the metacharacters inside the quotes, but it expands the variables
        var sb = new StringBuilder(CommandPrefix);
        sb.Append('"');
        foreach (var c in path)
        {
            AppendCharacter(sb, c);
        }

        sb.Append('"');

        var index = 0;
        foreach (var argument in arguments)
        {
            // cmd.exe ends the command at a line feed and removes the carriage returns, and a null character ends the command line
            if (argument.AsSpan().ContainsAny(InvalidArgumentCharacters))
                throw new ArgumentException($"The argument at index {index} contains a line break or a null character, which cannot be passed to a batch file.", nameof(arguments));

            sb.Append(' ');
            AppendArgument(sb, argument);
            index++;
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static void AppendArgument(StringBuilder sb, string argument)
    {
        // An empty argument must be quoted to exist. A trailing backslash is quoted so that it cannot escape a quote that the
        // batch file adds around the argument ("%~1")
        var quote = argument.Length is 0 || argument[^1] is '\\' || argument.AsSpan().ContainsAnyExcept(UnquotedCharacters);
        if (quote)
        {
            sb.Append('"');
        }

        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c is '\\')
            {
                backslashes++;
            }
            else
            {
                if (c is '"')
                {
                    // 2n backslashes and "" give n backslashes and a quote to the C runtime, and cmd.exe stays inside the quotes
                    sb.Append('\\', backslashes);
                    sb.Append('"');
                }

                backslashes = 0;
            }

            AppendCharacter(sb, c);
        }

        if (quote)
        {
            // 2n backslashes before the closing quote give n backslashes to the C runtime
            sb.Append('\\', backslashes);
            sb.Append('"');
        }
    }

    private static void AppendCharacter(StringBuilder sb, char c)
    {
        if (c is '%')
        {
            // cmd.exe expands %name% everywhere, quotes included, and %% is not an escape on the command line. The first %
            // stays: the name between it and the next % is empty. %cd:~,% then expands to nothing (the empty substring of the
            // current directory), and its last % is the original one, which no longer starts a name.
            sb.Append("%%cd:~,");
        }

        sb.Append(c);
    }

    private static ReadOnlySpan<char> NormalizePath(string path)
    {
        // CreateProcess ignores the quotes around the file name, and Windows ignores the trailing dots and spaces of a file
        // name: it runs "run.bat. " as "run.bat" (CVE-2024-43402 in Rust). cmd.exe does not, so they are removed.
        var result = path.AsSpan().Trim();
        if (result.Length >= 2 && result[0] is '"' && result[^1] is '"')
        {
            result = result[1..^1];
        }

        return result.TrimEnd(". ");
    }
}
