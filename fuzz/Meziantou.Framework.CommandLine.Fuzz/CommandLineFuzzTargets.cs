using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CommandLineFuzz;

/// <summary><see cref="CommandLineParser"/> returns every positional argument unchanged, and the named arguments without their prefix.</summary>
public static class CommandLineFuzzTargets
{
    private static readonly string[] HelpArguments = ["-?", "/?", "-help", "/help", "--help"];

    private static readonly string[] Tokens = ["-", "/", ":", "=", " ", "\t", "\r\n", "\0", "\u00A0", "\u3000", "a", "A", .. HelpArguments];

    // The arguments are separated by a null character
    private static readonly string[] Examples =
    [
        "", " ", "   ", "\t", " \r\n ", "\u00A0", "input.txt", "  input.txt", "\tinput.txt ", "/", "-", " /", "-=", "/:", "--verbose", "/tmp/file.txt",
        "/name=John\0/verbose\0input.txt\0--help", "-output:result.txt\0/Level=3\0/force\0input.txt", "/a=1\0/A=2", "/a=value1 \0value2", "  /name = value ",
        "-?", "/?", " /help", "\t--HELP", "first\0\0  second",
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("commandline-parser", Parse) { Seeds = GetSeeds, Dictionary = Tokens },
    ];

    private static void Parse(ReadOnlySpan<byte> data)
    {
        var args = FuzzText.Decode(data).Split('\0');
        var parser = new CommandLineParser();
        parser.Parse(args);

        var helpRequested = false;
        var namedArguments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var trimmed = arg.TrimStart();
            string? expected;
            if (arg.Length is 0)
            {
                expected = null;
            }
            else if (HelpArguments.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                helpRequested = true;
                expected = null;
            }
            else if (trimmed is ['-' or '/', ..])
            {
                expected = trimmed[1..];
                var separator = expected.AsSpan().IndexOfAny(':', '=');
                var name = separator < 0 ? expected : expected[..separator].Trim();
                namedArguments[name] = separator < 0 ? "" : expected[(separator + 1)..];
            }
            else
            {
                expected = arg;
            }

            FuzzAssert.Equal(expected, parser.GetArgument(i), "The argument at a position is not valid");
        }

        FuzzAssert.Equal(helpRequested, parser.HelpRequested, "HelpRequested is not valid");
        FuzzAssert.Equal(null, parser.GetArgument(-1), "An argument exists before the first position");
        FuzzAssert.Equal(null, parser.GetArgument(args.Length), "An argument exists after the last position");
        foreach (var (name, value) in namedArguments)
        {
            FuzzAssert.True(parser.HasArgument(name), "A named argument is missing");
            FuzzAssert.Equal(value, parser.GetArgument(name), "The value of a named argument is not valid");
        }
    }

    private static IEnumerable<FuzzSeed> GetSeeds() => Examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));
}
