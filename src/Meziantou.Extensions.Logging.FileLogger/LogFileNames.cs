namespace Meziantou.Extensions.Logging;

/// <summary>Creates and parses the names of the log files: <c>{prefix}{timestamp}[-{processId}][_{index}]{extension}[{compressionExtension}]</c>.</summary>
internal sealed class LogFileNames
{
    // Every algorithm on every target framework, as the files can come from a run that used other options
    private static readonly string[] CompressionExtensions = [".gz", ".br", ".zst"];

    private readonly RollInterval _rollInterval;
    private readonly string _timestampFormat;
    private readonly string _prefix;
    private readonly string _processId;
    private readonly string _extension;
    private readonly string _compressionExtension;

    /// <summary>Gets the directory that contains the log files.</summary>
    public string Directory { get; }

    /// <param name="directory">The directory of the options.</param>
    /// <param name="options">The options of the provider.</param>
    /// <param name="compressionExtension">The extension to add to the names of the new files, or an empty string.</param>
    public LogFileNames(string directory, FileLoggerOptions options, string compressionExtension)
    {
        // The prefix can contain a directory
        _prefix = Path.GetFileName(options.FileNamePrefix);
        Directory = Path.Combine(directory, options.FileNamePrefix[..^_prefix.Length]);
        _rollInterval = options.RollInterval;
        _timestampFormat = options.RollInterval switch
        {
            RollInterval.Hourly => "yyyy-MM-dd-HH",
            RollInterval.Daily => "yyyy-MM-dd",
            RollInterval.Monthly => "yyyy-MM",
            _ => "yyyy-MM-dd-HH-mm-ss",
        };
        _processId = options.IncludeProcessIdInFileName ? "-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) : "";
        _extension = options.FileNameExtension;
        _compressionExtension = compressionExtension;
    }

    /// <summary>Gets the start of the period of a file, which is the timestamp in its name.</summary>
    public DateTime GetPeriod(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        return _rollInterval switch
        {
            RollInterval.Hourly => new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, minute: 0, second: 0, DateTimeKind.Utc),
            RollInterval.Daily => new DateTime(utc.Year, utc.Month, utc.Day, hour: 0, minute: 0, second: 0, DateTimeKind.Utc),
            RollInterval.Monthly => new DateTime(utc.Year, utc.Month, day: 1, hour: 0, minute: 0, second: 0, DateTimeKind.Utc),
            _ => new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc),
        };
    }

    public string GetPath(DateTime period, int index) => GetPath(period, index, _compressionExtension);

    private string GetPath(DateTime period, int index, string compressionExtension)
    {
        // Timestamp first so the files sort chronologically by name
        var builder = new StringBuilder();
        builder.Append(_prefix);
        builder.Append(period.ToString(_timestampFormat, CultureInfo.InvariantCulture));
        builder.Append(_processId);
        if (index > 0)
        {
            // '_' sorts after '.', so the file names of a same period are ordered chronologically
            builder.Append('_').Append(index.ToString("000", CultureInfo.InvariantCulture));
        }

        builder.Append(_extension);
        builder.Append(compressionExtension);
        return Path.Combine(Directory, builder.ToString());
    }

    /// <summary>Gets the files of the directory whose name is one that a provider with these options creates, whatever their compression.</summary>
    public IEnumerable<LogFile> EnumerateFiles()
    {
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory))
        {
            var name = Path.GetFileName(path);
            if (TryParse(name, out var period, out var index, out var isCompressed))
                yield return new LogFile(Path.Combine(Directory, name), period, index, isCompressed);
        }
    }

    /// <summary>Gets the highest index of the files of a period, or -1 when the period has no file.</summary>
    /// <param name="period">The period of the files.</param>
    /// <param name="isCompressed">Whether a file with this index is compressed.</param>
    public int FindLastIndex(DateTime period, out bool isCompressed)
    {
        var lastIndex = -1;
        isCompressed = false;
        try
        {
            foreach (var file in EnumerateFiles())
            {
                if (file.Period != period || file.Index < lastIndex)
                    continue;

                isCompressed = file.IsCompressed || (file.Index == lastIndex && isCompressed);
                lastIndex = file.Index;
            }

            return lastIndex;
        }
        catch (UnauthorizedAccessException)
        {
            // The permissions of the directory can allow to create files, but not to list them. Look for each name instead
            lastIndex = -1;
            isCompressed = false;
            while (Exists(period, lastIndex + 1, out var nextIsCompressed))
            {
                lastIndex++;
                isCompressed = nextIsCompressed;
            }

            return lastIndex;
        }
    }

    private bool Exists(DateTime period, int index, out bool isCompressed)
    {
        var path = GetPath(period, index, compressionExtension: "");
        isCompressed = Array.Exists(CompressionExtensions, extension => File.Exists(path + extension));
        return isCompressed || File.Exists(path);
    }

    private bool TryParse(ReadOnlySpan<char> name, out DateTime period, out int index, out bool isCompressed)
    {
        period = default;
        index = 0;
        isCompressed = false;

        if (!name.StartsWith(_prefix, StringComparison.Ordinal))
            return false;

        name = name[_prefix.Length..];
        if (name.Length < _timestampFormat.Length ||
            !DateTime.TryParseExact(name[.._timestampFormat.Length], _timestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out period))
        {
            return false;
        }

        name = name[_timestampFormat.Length..];
        if (!name.StartsWith(_processId, StringComparison.Ordinal))
            return false;

        name = name[_processId.Length..];
        name = name[ParseIndex(name, out index)..];
        if (!name.StartsWith(_extension, StringComparison.Ordinal))
            return false;

        name = name[_extension.Length..];
        isCompressed = !name.IsEmpty;
        return !isCompressed || CompressionExtensions.AsSpan().Contains(name.ToString());
    }

    /// <summary>Parses the <c>_{index}</c> suffix, and returns its length, or 0 when there is none.</summary>
    private static int ParseIndex(ReadOnlySpan<char> value, out int index)
    {
        index = 0;
        if (value.IsEmpty || value[0] is not '_')
            return 0;

        var digits = value[1..];
        var length = digits.IndexOfAnyExceptInRange('0', '9');
        if (length < 0)
        {
            length = digits.Length;
        }

        // The index has at least 3 digits, and no leading zero when it has more. 9 digits always fit in an integer
        if (length is < 3 or > 9 || (length > 3 && digits[0] is '0'))
            return 0;

        index = int.Parse(digits[..length], NumberStyles.None, CultureInfo.InvariantCulture);
        return index is 0 ? 0 : length + 1;
    }

    /// <param name="Path">The path of the file.</param>
    /// <param name="Period">The timestamp in the name of the file.</param>
    /// <param name="Index">The index in the name of the file, or 0 when the name has none.</param>
    /// <param name="IsCompressed">Whether the name of the file has the extension of a compression algorithm.</param>
    internal readonly record struct LogFile(string Path, DateTime Period, int Index, bool IsCompressed);
}
