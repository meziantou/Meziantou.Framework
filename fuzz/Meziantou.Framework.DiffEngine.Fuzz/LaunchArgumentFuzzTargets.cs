using System.Globalization;
using System.Text;
using Meziantou.Framework.DiffEngine;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.DiffEngineFuzz;

/// <summary>A diff tool receives the paths unchanged, and no part of a path runs as a command.</summary>
public static class LaunchArgumentFuzzTargets
{
    private const char Separator = '\0';

    private static readonly DiffTool[] Tools = Enum.GetValues<DiffTool>();

    private static readonly string[] Tokens =
    [
        "\"", "\\", "\\\"", "\\\\", " ", "\t", "\n", "\r", "\0", "(", ")", "%", "%%", "!", "^", "^^", "<", ">", "&", "&&", "|", ",", ";", "=", "-", "/",
        "%MYVAR%", "%cd:~,%", "%1", "%*", "^\"", "^&", "C:\\", ".txt",
    ];

    // The path of the batch file, the file with the new content and the target file
    private static readonly string[] Examples =
    [
        "C:\\Tools\\code.cmd\0received.txt\0verified.txt",
        "C:\\Program Files\\Microsoft VS Code\\bin\\code.cmd\0D:\\R&D\\r.txt\0D:\\my snapshots\\r.txt",
        "C:\\100% R&D (x86)^\\code.cmd\0D:\\src\\a&marker&r.txt\0D:\\s\\%MYVAR%.txt",
        "code.cmd\0D:\\s\\a^b.txt\0D:\\s\\a^^&marker.txt",
        "code.cmd\0D:\\s\\a,b;c=d.txt\0D:\\dir\\",
        "code.cmd\0/tmp/a\" --wait \"x.txt\0/tmp/a\nb.txt",
        "code.cmd\0-a.png\0/b\\\\",
    ];

    [FuzzTarget("diffengine-launch-arguments")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void LaunchArguments(byte options, string text)
    {
        var parts = text.Split(Separator);
        if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty))
            return;

        var (batchFile, temp, target) = (parts[0], parts[1], parts[2]);
        var tool = Tools[options % Tools.Length];
        var arguments = DiffTools.GetLaunchArguments(tool).Right(temp, target);
        var expected = arguments.Select(argument => argument.Option + argument.Value).ToArray();

        var commandLine = string.Join(' ', arguments.Select(argument => argument.ToCommandLine()));
        AssertArguments(expected, SplitWindowsArguments(commandLine));

        // A path of Windows contains none of these characters
        if (batchFile.AsSpan().ContainsAny("\"\r\n"))
            return;

        var isSupported = !arguments.Any(argument => argument.Value.AsSpan().ContainsAny("\"\r\n"));
        string startArguments;
        try
        {
            startArguments = ResolvedTool.CreateBatchFileStartInfo(batchFile, arguments).Arguments;
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isSupported, "A supported path is rejected");
            return;
        }

        FuzzAssert.True(isSupported, "A path that a batch file cannot receive is accepted");

        const string Prefix = "/d /e:on /v:off /s /c \"";
        FuzzAssert.True(startArguments.StartsWith(Prefix, StringComparison.Ordinal) && startArguments[^1] is '"', $"cmd.exe does not get the expected switches: {startArguments}");

        // cmd.exe reads the command, then the command line of the tool, where the batch file wrote %*
        var command = ReadCmdCommand(startArguments[Prefix.Length..^1]);
        var batchFileCommand = '"' + batchFile + "\" ";
        FuzzAssert.True(command.StartsWith(batchFileCommand, StringComparison.Ordinal), $"The batch file is not started: {command}");

        var toolCommandLine = command[batchFileCommand.Length..];
        FuzzAssert.Equal(toolCommandLine, ReadCommandCharacters(toolCommandLine), "The batch file does not give the arguments it receives to the tool");
        AssertArguments(expected, SplitWindowsArguments(toolCommandLine));
    }

    private static string ReadCmdCommand(string command)
    {
        // cmd.exe expands the variables first, whatever the quotes and the ^
        const string EmptyExpansion = "%cd:~,%";
        var expanded = new StringBuilder();
        for (var i = 0; i < command.Length; i++)
        {
            if (command[i] is not '%' || command.AsSpan(i).StartsWith("%%", StringComparison.Ordinal))
            {
                expanded.Append(command[i]);
                continue;
            }

            FuzzAssert.True(command.AsSpan(i).StartsWith(EmptyExpansion, StringComparison.Ordinal), $"cmd.exe expands a variable at index {i}: {command}");
            i += EmptyExpansion.Length - 1;
        }

        return ReadCommandCharacters(expanded.ToString());
    }

    /// <summary>Removes the <c>^</c> that <c>cmd.exe</c> removes, and fails when it would interpret a character.</summary>
    private static string ReadCommandCharacters(string command)
    {
        var result = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c is '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                FuzzAssert.False(c is '&' or '|' or '<' or '>' or '(' or ')', $"cmd.exe interprets a character: {command}");
                if (c is '^')
                {
                    i++;
                    FuzzAssert.True(i < command.Length, "The command ends with an escape character");
                    c = command[i];
                }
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

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var tool in new[] { DiffTool.VisualStudioCode, DiffTool.TortoiseIDiff, DiffTool.WinMerge })
        {
            for (var i = 0; i < Examples.Length; i++)
            {
                yield return FuzzSeed.FromText($"{tool}-{i.ToString(CultureInfo.InvariantCulture)}", [(byte)tool], Examples[i]);
            }
        }
    }
}
