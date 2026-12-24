using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CommandLineFuzz;

/// <summary>The arguments that <see cref="CommandLineBuilder"/> quotes are read back unchanged by an implementation of the rules of Windows and of <c>cmd.exe</c>.</summary>
public static class CommandLineBuilderFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "\"", "\\", "\\\"", "\\\\", " ", "\t", "\n", "\v", "\r", "\0", "\u001A", "(", ")", "%", "%%", "!", "^", "<", ">", "&", "|", "&&", "%1", "%*",
        "%MYVAR%", "%MYVAR:x=y%", "%cd:~,%", "!MYVAR!", "cd:~,", "^%", "^\"",
    ];

    // The null character separates the arguments of the target of WindowsQuotedArguments
    private static readonly string[] Examples =
    [
        "", "a", "arg 1", @"\some\path with\spaces", @"a\\b", @"a\\\\b", "\"a", "a|b", "^ab", "ab^", "malicious argument\" & whoami", "\"malicious-argument\\^\"^&whoami\"",
        @"C:\Program Files\", "say \"hi\"", "\\\"", "\"\"", "arg1\0path with spaces\0normal", "\0", "a\0\0b", "first \\\0\"second\"",
        "100%", "100% (tested)", "%MYVAR%", "%%MYVAR%%", "%MYVAR:x=y%", "%cd:~,%", "%1 %*", "!MYVAR!", "a!b", "a\necho INJECTED", "a\r\nb", "a\u001Aecho INJECTED",
    ];

    [FuzzTarget("commandline-builder-windows")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WindowsQuotedArguments(string text)
    {
        var values = text.Split('\0');
        AssertArguments(values, SplitWindowsArguments(CommandLineBuilder.WindowsQuotedArguments(values)));
        foreach (var value in values)
        {
            AssertArguments([value], SplitWindowsArguments(CommandLineBuilder.WindowsQuotedArgument(value)));
        }
    }

    [FuzzTarget("commandline-builder-cmd")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WindowsCmdArguments(string value)
    {
        CheckCmdArguments(value, isBatchFile: false);
        CheckCmdArguments(value, isBatchFile: true);
    }

    private static void CheckCmdArguments(string value, bool isBatchFile)
    {
        var isSupported = value.AsSpan().IndexOfAny('\0', '\n', '\r') < 0 && !(isBatchFile && value.Contains('\u001A', StringComparison.Ordinal));
        string[] values = [value, "a b", value];
        string argument;
        string arguments;
        try
        {
            argument = isBatchFile ? CommandLineBuilder.WindowsBatchFileArgument(value) : CommandLineBuilder.WindowsCmdArgument(value);
            arguments = isBatchFile ? CommandLineBuilder.WindowsBatchFileArguments(values) : CommandLineBuilder.WindowsCmdArguments(values);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isSupported, "A supported argument is rejected");
            return;
        }

        FuzzAssert.True(isSupported, "An argument that cmd.exe cannot receive is accepted");
        AssertArguments([value], SplitWindowsArguments(ReadCmdCommand(argument, isBatchFile)));
        AssertArguments(values, SplitWindowsArguments(ReadCmdCommand(arguments, isBatchFile)));
    }

    /// <summary>Returns the command line that <c>cmd.exe</c> gives to the program, and fails when it would expand a variable or interpret a character of the arguments.</summary>
    private static string ReadCmdCommand(string command, bool isBatchFile)
    {
        // cmd.exe expands the variables first, whatever the quotes and the ^
        const string EmptyExpansion = "%cd:~,%";
        var expanded = new StringBuilder();
        for (var i = 0; i < command.Length; i++)
        {
            if (command[i] is not '%')
            {
                expanded.Append(command[i]);
            }
            else if (command.AsSpan(i).StartsWith("%%", StringComparison.Ordinal))
            {
                // Two percent signs are one in a batch file. On the command line, the first one is kept and the second one can start a variable.
                expanded.Append('%');
                if (isBatchFile)
                {
                    i++;
                }
            }
            else
            {
                FuzzAssert.True(!isBatchFile && command.AsSpan(i).StartsWith(EmptyExpansion, StringComparison.Ordinal), $"cmd.exe expands a variable at index {i}: {command}");
                i += EmptyExpansion.Length - 1;
            }
        }

        var result = new StringBuilder();
        for (var i = 0; i < expanded.Length; i++)
        {
            var c = expanded[i];
            if (c is '^')
            {
                i++;
                FuzzAssert.True(i < expanded.Length, "The command ends with an escape character");
                c = expanded[i];
            }
            else
            {
                FuzzAssert.False(c is '"' or '&' or '|' or '<' or '>' or '(' or ')', $"cmd.exe interprets a character: {command}");
            }

            result.Append(c);
        }

        return result.ToString();
    }

    /// <summary>Splits a command line with the rules of the Microsoft C runtime.</summary>
    private static List<string> SplitWindowsArguments(string commandLine)
    {
        var result = new List<string>();
        var index = 0;
        while (true)
        {
            while (index < commandLine.Length && commandLine[index] is ' ' or '\t')
            {
                index++;
            }

            if (index == commandLine.Length)
                return result;

            var argument = new StringBuilder();
            var inQuotes = false;
            while (index < commandLine.Length && (inQuotes || commandLine[index] is not (' ' or '\t')))
            {
                var backslashes = 0;
                while (index < commandLine.Length && commandLine[index] is '\\')
                {
                    backslashes++;
                    index++;
                }

                if (index == commandLine.Length || commandLine[index] is not '"')
                {
                    argument.Append('\\', backslashes);
                    if (backslashes is 0)
                    {
                        argument.Append(commandLine[index]);
                        index++;
                    }

                    continue;
                }

                argument.Append('\\', backslashes / 2);
                index++;
                if (backslashes % 2 is 1)
                {
                    argument.Append('"');
                }
                else if (inQuotes && index < commandLine.Length && commandLine[index] is '"')
                {
                    argument.Append('"');
                    index++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }

            FuzzAssert.False(inQuotes, "A quote is not closed");
            result.Add(argument.ToString());
        }
    }

    private static void AssertArguments(string[] expected, List<string> actual)
    {
        FuzzAssert.Equal(expected.Length, actual.Count, "The number of arguments is not valid");
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.Equal(expected[i], actual[i], "An argument is not read back unchanged");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds() => Examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));
}
