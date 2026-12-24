using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Finds the images a Dockerfile pulls, so a build can be given the credentials of their registries.</summary>
internal static class DockerfileBaseImages
{
    /// <summary>Takes the place of a value that is not known, such as the one of an argument without a value. A Dockerfile cannot contain it.</summary>
    private const char Unresolved = '\0';

    /// <summary>A value longer than this is given up: it is not an image, and arguments that repeat one another grow exponentially.</summary>
    private const int MaxValueLength = 4096;

    /// <summary>Lists the images of the <c>FROM</c> instructions, of the <c>--from</c> options of <c>COPY</c> and of the mounts of <c>RUN</c>, leaving out the stages of the Dockerfile itself.</summary>
    /// <param name="content">The content of the Dockerfile.</param>
    /// <param name="buildArguments">The build arguments, which replace the default values of the <c>ARG</c> instructions that come before the first <c>FROM</c>.</param>
    /// <returns>The image references, in the order they appear. When a part of a reference depends on a value that is not known, only what comes before it is returned, which is enough to know the registry.</returns>
    public static List<string> Parse(string content, IEnumerable<KeyValuePair<string, string>> buildArguments)
        => [.. ParseReferences(content, buildArguments).Select(static reference => reference.Name).Where(static name => name.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Lists the images like <see cref="Parse"/>, and tells the references that are complete from the ones that only give a registry, or nothing.</summary>
    public static List<Reference> ParseReferences(string content, IEnumerable<KeyValuePair<string, string>> buildArguments)
    {
        content = content.Replace(Unresolved, ' ');
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in buildArguments)
            overrides[name] = value;

        var escape = GetEscapeCharacter(content);
        var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var images = new List<Reference>();
        var seenFrom = false;
        foreach (var instruction in ReadInstructions(content, escape))
        {
            var tokens = instruction.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
                continue;

            var keyword = tokens[0].ToUpperInvariant();
            if (keyword is "ARG" && !seenFrom)
            {
                // Only the arguments declared before the first FROM can be used in a FROM instruction.
                foreach (var declaration in SplitWords(instruction, escape).Skip(1))
                {
                    var separator = declaration.IndexOf('=', StringComparison.Ordinal);
                    var name = separator < 0 ? declaration : declaration[..separator];
                    if (overrides.TryGetValue(name, out var overrideValue))
                        arguments[name] = overrideValue;
                    else if (separator >= 0)
                        arguments[name] = Expand(declaration[(separator + 1)..], arguments, escape);
                }
            }
            else if (keyword is "FROM")
            {
                seenFrom = true;
                string? platform = null;
                var index = 1;
                while (index < tokens.Length && tokens[index].StartsWith("--", StringComparison.Ordinal))
                {
                    if (tokens[index].StartsWith("--platform=", StringComparison.OrdinalIgnoreCase))
                        platform = GetPlatform(tokens[index]["--platform=".Length..]);

                    index++;
                }

                if (index >= tokens.Length)
                    continue;

                AddImage(Expand(tokens[index], arguments, escape), platform);
                if (index + 2 < tokens.Length && string.Equals(tokens[index + 1], "AS", StringComparison.OrdinalIgnoreCase))
                    stages.Add(tokens[index + 2]);
            }
            else if (keyword is "COPY")
            {
                foreach (var token in GetOptions(tokens))
                {
                    if (token.StartsWith("--from=", StringComparison.OrdinalIgnoreCase))
                        AddImage(Expand(token["--from=".Length..], arguments, escape));
                }
            }
            else if (keyword is "RUN")
            {
                foreach (var token in GetOptions(tokens))
                {
                    if (!token.StartsWith("--mount=", StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (var option in token["--mount=".Length..].Split(','))
                    {
                        if (option.StartsWith("from=", StringComparison.OrdinalIgnoreCase))
                            AddImage(Expand(option["from=".Length..], arguments, escape));
                    }
                }
            }
        }

        return images;

        string? GetPlatform(string value)
        {
            // The builder defines this variable: it is its own platform
            if (value.Trim('"', '{', '}', '$') is "BUILDPLATFORM")
                return "";

            var platform = Expand(value, arguments, escape);
            return platform.Contains(Unresolved, StringComparison.Ordinal) ? null : platform;
        }

        void AddImage(string image, string? platform = null)
        {
            // A stage of the Dockerfile, or a stage by its index, is not pulled.
            if (image.Length is 0 || stages.Contains(image) || int.TryParse(image, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return;

            if (string.Equals(image, "scratch", StringComparison.OrdinalIgnoreCase))
                return;

            var isComplete = true;
            var unresolved = image.IndexOf(Unresolved, StringComparison.Ordinal);
            if (unresolved >= 0)
            {
                isComplete = false;

                // What comes before the last slash tells the registry. Without it, the unknown value can hold a registry.
                var separator = image.AsSpan(0, unresolved).LastIndexOf('/');
                if (separator < 0)
                {
                    // The name of a stage can be computed too: FROM build-${TARGETARCH}
                    var start = image[..unresolved];
                    if (start.Length > 0 && stages.Any(stage => stage.StartsWith(start, StringComparison.OrdinalIgnoreCase)))
                        return;

                    image = "";
                }
                else
                {
                    var tagSeparator = image.AsSpan(separator, unresolved - separator).IndexOfAny(':', '@');
                    image = tagSeparator >= 0 ? image[..(separator + tagSeparator)] : image[..(separator + 1)];
                }
            }

            if (!images.Exists(reference => string.Equals(reference.Name, image, StringComparison.Ordinal) && string.Equals(reference.Platform, platform, StringComparison.Ordinal)))
                images.Add(new Reference(image, isComplete, platform));
        }
    }

    /// <summary>Determines whether an instruction of the Dockerfile has a heredoc, which only BuildKit supports.</summary>
    public static bool HasHeredoc(string content)
    {
        content = content.Replace(Unresolved, ' ');
        var escape = GetEscapeCharacter(content);
        return ReadInstructions(content, escape).Any(instruction => GetHeredocs(instruction, escape).Count > 0);
    }

    /// <summary>The options of an instruction, which come before its arguments.</summary>
    private static IEnumerable<string> GetOptions(string[] tokens) => tokens.Skip(1).TakeWhile(static token => token.StartsWith("--", StringComparison.Ordinal));

    /// <summary>Gets the escape character, which a parser directive at the top of the Dockerfile can change.</summary>
    private static char GetEscapeCharacter(string content)
    {
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            // The directives come first: anything else, such as a comment or an empty line, ends them.
            var directive = line.AsSpan().Trim().TrimStart('\uFEFF');
            if (!directive.StartsWith("#", StringComparison.Ordinal))
                break;

            directive = directive[1..];
            var separator = directive.IndexOf('=');
            if (separator < 0)
                break;

            var name = directive[..separator].Trim();
            if (name.IsEmpty || name.ContainsAnyExcept(DirectiveNameCharacters))
                break;

            if (name.Equals("escape", StringComparison.OrdinalIgnoreCase))
                return directive[(separator + 1)..].Trim() is "`" ? '`' : '\\';
        }

        return '\\';
    }

    private static readonly System.Buffers.SearchValues<char> DirectiveNameCharacters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");

    /// <summary>Joins the lines that end with the escape character, and drops the comments, the empty lines and the content of the heredocs.</summary>
    private static IEnumerable<string> ReadInstructions(string content, char escape)
    {
        var current = new StringBuilder();
        var isContinuation = false;
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.AsSpan().Trim();
            if (trimmed.IsEmpty || trimmed[0] is '#')
                continue;

            // The spaces at the beginning of a continued line are a part of the instruction
            var text = isContinuation ? line.AsSpan().TrimEnd() : trimmed;
            if (text[^1] == escape && (text.Length is 1 || text[^2] != escape))
            {
                current.Append(text[..^1]);
                isContinuation = true;
                continue;
            }

            current.Append(text);
            var instruction = current.ToString();
            current.Clear();
            isContinuation = false;
            yield return instruction;

            foreach (var (terminator, stripTabs) in GetHeredocs(instruction, escape))
            {
                while (reader.ReadLine() is { } bodyLine)
                {
                    if (string.Equals(stripTabs ? bodyLine.TrimStart('\t') : bodyLine, terminator, StringComparison.Ordinal))
                        break;
                }
            }
        }

        if (current.Length > 0)
            yield return current.ToString();
    }

    /// <summary>Gets the heredocs of an instruction, whose content follows it.</summary>
    private static List<(string Terminator, bool StripTabs)> GetHeredocs(string instruction, char escape)
    {
        var result = new List<(string, bool)>();
        if (!instruction.Contains("<<", StringComparison.Ordinal))
            return result;

        var words = SplitWords(instruction, escape);
        if (words.Count is 0)
            return result;

        var keywordIndex = string.Equals(words[0], "ONBUILD", StringComparison.OrdinalIgnoreCase) && words.Count > 1 ? 1 : 0;
        if (words[keywordIndex].ToUpperInvariant() is not ("RUN" or "COPY" or "ADD"))
            return result;

        foreach (var word in words.Skip(keywordIndex + 1))
        {
            // [file descriptor]<<[-]name
            var text = word.AsSpan().TrimStart("0123456789");
            if (!text.StartsWith("<<", StringComparison.Ordinal))
                continue;

            text = text[2..];
            var stripTabs = text.StartsWith("-", StringComparison.Ordinal);
            if (stripTabs)
                text = text[1..];

            if (text.IsEmpty || text.Contains('<'))
                continue;

            var name = RemoveQuotes(text, escape);
            if (name.Length > 0)
                result.Add((name, stripTabs));
        }

        return result;
    }

    /// <summary>Splits an instruction on the white spaces that are not in a quoted text. The quotes are kept.</summary>
    private static List<string> SplitWords(string instruction, char escape)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        for (var i = 0; i < instruction.Length; i++)
        {
            var c = instruction[i];
            if (c == escape && quote is not '\'' && i + 1 < instruction.Length)
            {
                current.Append(c).Append(instruction[++i]);
                continue;
            }

            if (quote is '\0' && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                    words.Add(current.ToString());

                current.Clear();
                continue;
            }

            if (quote is '\0' && c is '"' or '\'')
                quote = c;
            else if (quote == c)
                quote = '\0';

            current.Append(c);
        }

        if (current.Length > 0)
            words.Add(current.ToString());

        return words;
    }

    private static string RemoveQuotes(ReadOnlySpan<char> value, char escape)
    {
        var result = new StringBuilder(value.Length);
        var quote = '\0';
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == escape && quote is not '\'' && i + 1 < value.Length)
                result.Append(value[++i]);
            else if (quote is '\0' && c is '"' or '\'')
                quote = c;
            else if (quote is not '\0' && quote == c)
                quote = '\0';
            else
                result.Append(c);
        }

        return result.ToString();
    }

    /// <summary>Replaces the variables of a word and removes its quotes, with the rules of a Dockerfile. A value that is not known becomes <see cref="Unresolved"/>.</summary>
    private static string Expand(string value, Dictionary<string, string> arguments, char escape)
    {
        var index = 0;
        var result = new StringBuilder(value.Length);
        Expand(value, ref index, result, arguments, escape, isNested: false, depth: 0);
        return result.Length > MaxValueLength ? Unresolved.ToString() : result.ToString();
    }

    private static void Expand(string value, ref int index, StringBuilder result, Dictionary<string, string> arguments, char escape, bool isNested, int depth)
    {
        var isInDoubleQuotes = false;
        while (index < value.Length && result.Length <= MaxValueLength)
        {
            var c = value[index];
            if (isNested && !isInDoubleQuotes && c is '}')
                return;

            if (c == escape && index + 1 < value.Length)
            {
                result.Append(value[index + 1]);
                index += 2;
            }
            else if (c is '"')
            {
                isInDoubleQuotes = !isInDoubleQuotes;
                index++;
            }
            else if (c is '\'' && !isInDoubleQuotes)
            {
                // Nothing is replaced between single quotes
                var close = value.IndexOf('\'', index + 1, StringComparison.Ordinal);
                if (close < 0)
                    close = value.Length;

                result.Append(value.AsSpan((index + 1)..close));
                index = Math.Min(close + 1, value.Length);
            }
            else if (c is '$')
            {
                index++;
                ExpandVariable(value, ref index, result, arguments, escape, depth);
            }
            else
            {
                result.Append(c);
                index++;
            }
        }
    }

    /// <summary>Replaces a variable, whose name starts at <paramref name="index"/>, after the dollar sign.</summary>
    private static void ExpandVariable(string value, ref int index, StringBuilder result, Dictionary<string, string> arguments, char escape, int depth)
    {
        // The names nest in the default values. No Dockerfile nests that deep: the value is given up rather than the stack.
        const int MaxDepth = 32;

        var hasBraces = index < value.Length && value[index] is '{';
        if (hasBraces)
            index++;

        var nameStart = index;
        while (index < value.Length && (char.IsAsciiLetterOrDigit(value[index]) || value[index] is '_'))
            index++;

        var name = value[nameStart..index];
        if (!hasBraces)
        {
            if (name.Length is 0)
                result.Append('$');
            else
                result.Append(arguments.TryGetValue(name, out var simpleValue) ? simpleValue : Unresolved);

            return;
        }

        var isSet = arguments.TryGetValue(name, out var argumentValue);
        var isEmptyLikeUnset = index < value.Length && value[index] is ':';
        if (isEmptyLikeUnset)
            index++;

        var operation = index < value.Length ? value[index] : '\0';
        if (operation is '}' && !isEmptyLikeUnset)
        {
            index++;
            result.Append(isSet && name.Length > 0 ? argumentValue : Unresolved);
            return;
        }

        if (operation is not ('-' or '+' or '?') || depth >= MaxDepth)
        {
            // Not a modifier this class knows: the end of the word is not known either
            result.Append(Unresolved);
            index = value.Length;
            return;
        }

        index++;
        var word = new StringBuilder();
        Expand(value, ref index, word, arguments, escape, isNested: true, depth + 1);
        if (index < value.Length)
            index++;

        var hasValue = isSet && (!isEmptyLikeUnset || argumentValue!.Length > 0);
        switch (operation)
        {
            case '-':
                if (hasValue)
                    result.Append(argumentValue);
                else
                    result.Append(word);

                break;

            case '+':
                if (hasValue)
                    result.Append(word);

                break;

            default:
                if (hasValue)
                    result.Append(argumentValue);
                else
                    result.Append(Unresolved);

                break;
        }
    }

    /// <summary>An image a Dockerfile uses.</summary>
    /// <param name="Name">The reference of the image, or the beginning of it when it is not complete. It is empty when nothing is known about the registry.</param>
    /// <param name="IsComplete">Whether the whole reference is known. Otherwise, <paramref name="Name"/> only tells the registry.</param>
    /// <param name="Platform">The platform the instruction asks for: <see langword="null"/> for the one the image is built for, and an empty string for the one of the builder.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Reference(string Name, bool IsComplete, string? Platform);
}
