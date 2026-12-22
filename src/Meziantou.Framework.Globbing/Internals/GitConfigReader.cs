namespace Meziantou.Framework.Globbing.Internals;

/// <summary>Reads the settings of the <c>config</c> file of a git repository that change how paths are ignored.</summary>
internal static class GitConfigReader
{
    /// <summary>Reads the <c>core.ignorecase</c> setting. It is <see langword="false"/> when the file does not exist or does not set it.</summary>
    public static bool ReadIgnoreCase(string path)
    {
        try
        {
            using var stream = GlobCollection.OpenGitIgnoreFile(path);

            // git only skips the byte order mark of UTF-8, and never reads the file as UTF-16
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            return ParseIgnoreCase(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static bool ParseIgnoreCase(ReadOnlySpan<char> content)
    {
        var result = false;
        var isCoreSection = false;
        var isContinuation = false;
        var isInQuotes = false;

        // The value of the setting when the previous line set it and continues on the current one
        string? continuedValue = null;
        foreach (var range in content.Split('\n'))
        {
            var isValue = isContinuation;
            if (!isContinuation)
            {
                isInQuotes = false;
            }

            var line = RemoveComment(content[range].TrimEnd('\r'), ref isInQuotes, out isContinuation);
            if (isValue)
            {
                if (continuedValue is not null)
                {
                    continuedValue = string.Concat(continuedValue, line);
                    result = ParseBoolean(continuedValue);
                }

                continue;
            }

            continuedValue = null;
            line = line.Trim();

            if (line.StartsWith('['))
            {
                var end = line.IndexOf(']');
                if (end < 0)
                    continue;

                isCoreSection = line[1..end].Trim().Equals("core", StringComparison.OrdinalIgnoreCase);

                // The first setting of a section can follow its name
                line = line[(end + 1)..].Trim();
            }

            if (!isCoreSection || line.IsEmpty)
                continue;

            // The last value wins, and a setting without a value is true
            var separatorIndex = line.IndexOf('=');
            var name = separatorIndex < 0 ? line : line[..separatorIndex];
            if (name.Trim().Equals("ignorecase", StringComparison.OrdinalIgnoreCase))
            {
                result = separatorIndex < 0 || ParseBoolean(line[(separatorIndex + 1)..].ToString());
                continuedValue = isContinuation && separatorIndex >= 0 ? line[(separatorIndex + 1)..].ToString() : null;
            }
        }

        return result;
    }

    // A line ending with a '\' continues on the next one, unless the '\' is escaped or belongs to a comment
    private static ReadOnlySpan<char> RemoveComment(ReadOnlySpan<char> line, ref bool isInQuotes, out bool isContinued)
    {
        isContinued = false;
        for (var i = 0; i < line.Length; i++)
        {
            switch (line[i])
            {
                case '\\' when i == line.Length - 1:
                    isContinued = true;
                    return line[..i];

                case '\\':
                    i++;
                    break;

                case '"':
                    isInQuotes = !isInQuotes;
                    break;

                case '#' or ';' when !isInQuotes:
                    return line[..i];
            }
        }

        return line;
    }

    private static bool ParseBoolean(string value)
    {
        // The quotes can surround any part of the value
        value = value.Replace("\"", "", StringComparison.Ordinal).Trim();
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("on", StringComparison.OrdinalIgnoreCase))
            return true;

        return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number != 0;
    }
}
