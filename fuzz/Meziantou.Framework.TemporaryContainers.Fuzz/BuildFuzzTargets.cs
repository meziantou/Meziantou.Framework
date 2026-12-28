using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Fuzz;

/// <summary>The files of a build context that the library reads: the <c>.dockerignore</c> file, the Dockerfile, and the progress of the build.</summary>
public static partial class BuildFuzzTargets
{
    private static readonly string[] IgnoreTokens =
    [
        "**", "*", "?", "[", "]", "[^", "[a-z]", "-", "\\", "!", "#", "/", "**/", "/**", "./", "../", "\n", "\r\n", "\uFEFF", "**.pem", "!**.pem",
        "src", "bin", "obj", "a.txt", ".git",
    ];

    private static readonly string[] DockerfileTokens =
    [
        "FROM ", "ARG ", "COPY ", "ADD ", "RUN ", "ONBUILD ", " AS ", "--from=", "--platform=", "--mount=type=bind,from=", "$", "${", "}", ":-", ":+", ":?", "-", "+",
        "<<EOF", "<<-EOF", "\nEOF\n", "\\\n", "`\n", "# escape=`\n", "\"", "'", "\n", "scratch", "$BUILDPLATFORM", "r.example.com/app:1",
    ];

    /// <summary>The input is a path of the context on the first line, then the content of the <c>.dockerignore</c> file.</summary>
    [FuzzTarget("temporary-containers-dockerignore", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetDockerIgnoreSeeds))]
    [FuzzDictionary(nameof(IgnoreTokens))]
    internal static void Dockerignore(string input)
    {
        var separator = input.IndexOf('\n', StringComparison.Ordinal);
        if (separator < 0)
            return;

        var path = input[..separator];
        var content = input[(separator + 1)..];
        if (path.Split('/').Any(static segment => segment is "" or "." or ".."))
            return;

        DockerIgnore? ignore = null;
        try
        {
            // Reading the file removes the byte order mark
            ignore = DockerIgnore.Parse(content is ['\uFEFF', ..] ? content[1..] : content, alwaysIncludedPaths: []);
        }
        catch (ContainerRuntimeException)
        {
        }

        if (ignore is not null)
        {
            // The walk of a directory skips the directories that no exception can bring something back from
            var excluded = ignore.IsExcluded(path);
            var walked = IsIncludedByAWalk(ignore, path);
            FuzzAssert.True(excluded != walked, $"The walk {(walked ? "sends" : "does not send")} {FuzzText.Escape(path)} with {FuzzText.Escape(content)}");
        }

        // A context is only copied when an exception can change what the walk of an excluded directory sends
        if (ignore is { HasExceptions: false })
        {
            for (var index = path.IndexOf('/', StringComparison.Ordinal); index >= 0; index = path.IndexOf('/', index + 1, StringComparison.Ordinal))
                FuzzAssert.False(ignore.CanIncludeBelow(path[..index]), $"{FuzzText.Escape(content)} has no exception, and brings something back below {FuzzText.Escape(path[..index])}");
        }

        if (!CanCompare(content) || !CanCompare(path))
            return;

        var moby = MobyPatternMatcher.TryCreate(content);
        FuzzAssert.True(moby is null == ignore is null, $"docker {(moby is null ? "refuses" : "accepts")} {FuzzText.Escape(content)}");
        if (moby is null || ignore is null)
            return;

        FuzzAssert.True(moby.IsExcluded(path) == ignore.IsExcluded(path), $"docker {(moby.IsExcluded(path) ? "excludes" : "sends")} {FuzzText.Escape(path)} with {FuzzText.Escape(content)}");
    }

    /// <summary>
    /// Gets whether the port reads the text like docker does. moby copies some characters to a regular expression as they are, so they
    /// take a meaning they do not have in a pattern: a letter after a backslash, a wildcard or a bracket in a class, and a circumflex
    /// outside of one. The library reads them as a pattern does. The regular expressions of .NET also count a surrogate pair as two characters,
    /// and Go ends a line at a line feed only.
    /// </summary>
    private static bool CanCompare(string text)
        => !text.Any(char.IsSurrogate) && !LoneCarriageReturnRegex().IsMatch(text) && !AmbiguousPatternRegex().IsMatch(text);

    private static bool IsIncludedByAWalk(DockerIgnore ignore, string path)
    {
        bool[]? matches = null;
        for (var index = path.IndexOf('/', StringComparison.Ordinal); index >= 0; index = path.IndexOf('/', index + 1, StringComparison.Ordinal))
        {
            var directory = path[..index];
            if (ignore.IsDirectoryExcluded(directory, matches, out matches) && !ignore.CanIncludeBelow(directory))
                return false;
        }

        return !ignore.IsExcluded(path, matches);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDockerIgnoreSeeds()
    {
        var source = FuzzResources.ReadText(typeof(BuildFuzzTargets).Assembly, "DockerApiRuntimeTests.cs");
        var index = 0;
        foreach (Match match in IgnoreInlineDataRegex().Matches(source))
        {
            index++;
            yield return FuzzSeed.FromText("unit-test-" + index.ToString(CultureInfo.InvariantCulture), match.Groups["path"].Value + "\n" + match.Groups["pattern"].Value);
        }

        yield return FuzzSeed.FromText("exception", "src/a/b.txt\n# comment\n*\n!src/a\nsrc/a/*.md\n");
        yield return FuzzSeed.FromText("exception-of-a-suffix", "certs/a.pem\n*\n!**.pem\n");
        yield return FuzzSeed.FromText("pattern-after-an-exception", "a/b\na\n!a/b\na\n");
        yield return FuzzSeed.FromText("many-wildcards", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n*a*a*a*a*a*a*a*a*a*a*b\n");
        yield return FuzzSeed.FromText("invalid", "a\n[z\n");
    }

    [FuzzTarget("temporary-containers-dockerfile")]
    [FuzzSeedSource(nameof(GetDockerfileSeeds))]
    [FuzzDictionary(nameof(DockerfileTokens))]
    internal static void Dockerfile(string content)
    {
        KeyValuePair<string, string>[] arguments = [new("BASE", "registry.example.com/base:1"), new("EMPTY", "")];
        foreach (var reference in DockerfileBaseImages.ParseReferences(content, arguments))
        {
            FuzzAssert.True((reference.Name.Length > 0 || !reference.IsComplete) && !reference.Name.Contains('\0', StringComparison.Ordinal), $"The image {FuzzText.Escape(reference.Name)} of {FuzzText.Escape(content)} is not valid");
            _ = DockerRegistryAuthProvider.GetRegistryFromImageName(reference.Name);
        }

        // An instruction at the end of the file is read, unless what comes before continues on its line or is a heredoc
        const string LastImage = "last.example.com/app:1";
        if (DockerfileBaseImages.HasHeredoc(content) || content.Contains(LastImage, StringComparison.OrdinalIgnoreCase) || content.TrimEnd().EndsWith('\\', StringComparison.Ordinal) || content.TrimEnd().EndsWith('`', StringComparison.Ordinal))
            return;

        // A comment does not end a continued line, so an escape character before the last lines matters too
        if (content.Contains('\\', StringComparison.Ordinal) || content.Contains('`', StringComparison.Ordinal))
            return;

        FuzzAssert.True(DockerfileBaseImages.Parse(content + "\nFROM " + LastImage, arguments).Contains(LastImage), $"The last instruction after {FuzzText.Escape(content)} is not read");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDockerfileSeeds()
    {
        var source = FuzzResources.ReadText(typeof(BuildFuzzTargets).Assembly, "DockerApiRuntimeTests.cs");
        var index = 0;
        foreach (Match match in DockerfileInlineDataRegex().Matches(source))
        {
            index++;
            yield return FuzzSeed.FromText("unit-test-" + index.ToString(CultureInfo.InvariantCulture), match.Groups["content"].Value.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal));
        }

        yield return FuzzSeed.FromText("stages", "# syntax=docker/dockerfile:1\nARG V\nFROM --platform=$BUILDPLATFORM ${BASE} AS build\nRUN --mount=type=bind,from=a.example.com/x,target=/x \\\n  true\nFROM build\nCOPY --from=b.example.com/y:$V /a /a\n");
        yield return FuzzSeed.FromText("repeated-argument", "ARG A=aaaaaaaaaaaaaaaa\n" + string.Concat(Enumerable.Repeat("ARG A=$A$A\n", 64)) + "FROM $A\n");
        yield return FuzzSeed.FromText("nested-defaults", "FROM " + string.Concat(Enumerable.Repeat("${A:-", 64)));
    }

    /// <summary>The input is the length of the first message, then the messages. A message is untrusted, so any content gives a text that is not longer than the message.</summary>
    [FuzzTarget("temporary-containers-buildkit-trace")]
    [FuzzSeedSource(nameof(GetBuildKitTraceSeeds))]
    internal static void BuildKitTrace(byte firstLength, ReadOnlySpan<byte> messages)
    {
        var length = Math.Min(firstLength, messages.Length);
        var reader = new BuildKitTraceReader();
        CheckMessage(messages[..length]);
        CheckMessage(messages[length..]);

        void CheckMessage(ReadOnlySpan<byte> message)
        {
            // A character needs a byte, and the decoder keeps at most 3 bytes of the previous message of each step
            var text = reader.Read(message);
            FuzzAssert.True(text.Length <= (message.Length * 4) + 4, $"A message of {message.Length} bytes gives {text.Length} characters");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBuildKitTraceSeeds()
    {
        byte[] vertex = [.. Field(1, [.. Field(1, "sha256:1"u8), .. Field(3, "[2/2] RUN echo a"u8), .. Field(5, [8, 1])])];
        byte[] log = [.. Field(3, [.. Field(1, "sha256:1"u8), 24, 1, .. Field(4, [(byte)'a', (byte)'\n', 0xC3])])];
        byte[] end = [.. Field(3, [.. Field(1, "sha256:1"u8), .. Field(4, [0xA9, (byte)'\n'])])];
        yield return ("step", [0, .. vertex]);
        yield return ("character-split-between-messages", [(byte)(vertex.Length + log.Length), .. vertex, .. log, .. end]);
        yield return ("invalid-length", [0, 10, 200, 1]);

        static byte[] Field(int number, ReadOnlySpan<byte> value) => [(byte)((number << 3) | 2), (byte)value.Length, .. value];
    }

    [GeneratedRegex("\r(?!\n)", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex LoneCarriageReturnRegex();

    // A backslash before a letter, a digit or a line end, a class with a special character, and a circumflex that does not negate a class
    [GeneratedRegex(@"\\[\w\s]|\[\^?[^\]\n]*[*?\[\\/.+(){}|$^#&~\s]|(?<!\[)\^", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex AmbiguousPatternRegex();

    [GeneratedRegex("""\[InlineData\("(?<pattern>[^"\\]*)", "(?<path>[^"\\]+)", (true|false)\)\]""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex IgnoreInlineDataRegex();

    [GeneratedRegex("""\[InlineData\("(?<content>(ARG|FROM|#)([^"\\]|\\.)*)", ".*"\)\]""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex DockerfileInlineDataRegex();
}
