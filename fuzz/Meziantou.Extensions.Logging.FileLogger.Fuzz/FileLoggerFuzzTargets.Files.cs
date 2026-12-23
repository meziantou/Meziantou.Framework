using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging;

namespace Meziantou.Extensions.Logging.FileLogger.Fuzz;

/// <summary>
/// <c>filelogger-files</c>: runs a sequence of messages, clock changes and restarts, then reads the files ordered by name. They
/// must contain every message once, in the order they were logged. With a retention policy, only the oldest ones can be missing.
/// </summary>
/// <remarks>
/// The input starts with a byte for each of the options: the roll interval, the size limit, the number of files to keep, the
/// compression, and whether to append. Each operation is one byte, followed by its argument (one byte).
/// </remarks>
public static partial class FileLoggerFuzzTargets
{
    private const int MaxOperations = 48;

    private static readonly long?[] SizeLimits = [null, 1, 40, 200];
    private static readonly int?[] RetentionLimits = [null, 1, 2, 4];
    private static readonly (LogFileCompression, LogFileCompressionMode)[] CompressionModes =
    [
        (LogFileCompression.None, LogFileCompressionMode.Continuous),
        (LogFileCompression.GZip, LogFileCompressionMode.Continuous),
        (LogFileCompression.GZip, LogFileCompressionMode.OnRoll),
        (LogFileCompression.Brotli, LogFileCompressionMode.OnRoll),
    ];

    private static readonly TimeSpan[] ClockChanges =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(12),
        TimeSpan.FromDays(20),
    ];

    private enum FileOperation
    {
        Log,
        LogMany,
        Advance,
        GoBack,
        Flush,
        Restart,
        CreateOtherFile,
        Count,
    }

    [FuzzTarget("filelogger-files", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetFilesSeeds))]
    internal static void Files(ReadOnlySpan<byte> data)
    {
        var directory = Directory.CreateTempSubdirectory("filelogger-fuzz");
        try
        {
            RunFiles(directory.FullName, data);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void RunFiles(string directory, ReadOnlySpan<byte> data)
    {
        var options = new FileLoggerOptions
        {
            Directory = directory,
            FileNamePrefix = "app-",
            IncludeProcessIdInFileName = false,
            TimestampFormat = null,
            IncludeCategory = false,
            IncludeLogLevel = false,
            RollInterval = (RollInterval)(FuzzReader.ReadByte(ref data) % 4),
            MaxFileSizeInBytes = FuzzReader.Pick(SizeLimits, FuzzReader.ReadByte(ref data)),
            MaxRetainedFiles = FuzzReader.Pick(RetentionLimits, FuzzReader.ReadByte(ref data)),
        };
        (options.Compression, options.CompressionMode) = FuzzReader.Pick(CompressionModes, FuzzReader.ReadByte(ref data));
        options.Append = FuzzReader.ReadByte(ref data) % 2 is 1;

        var timeProvider = new ManualTimeProvider { UtcNow = StartDate };
        var latestDate = StartDate;
        var messages = new List<string>();
        var otherFiles = new HashSet<string>(StringComparer.Ordinal);
        var provider = new FileLoggerProvider(options, timeProvider);
        try
        {
            for (var i = 0; i < MaxOperations && !data.IsEmpty; i++)
            {
                var operation = (FileOperation)(FuzzReader.ReadByte(ref data) % (int)FileOperation.Count);
                var argument = FuzzReader.ReadByte(ref data);
                switch (operation)
                {
                    case FileOperation.Log:
                        Log(argument);
                        break;

                    case FileOperation.LogMany:
                        for (var j = 0; j < argument % 16; j++)
                        {
                            Log(j);
                        }

                        break;

                    case FileOperation.Advance:
                        timeProvider.UtcNow += FuzzReader.Pick(ClockChanges, argument);
                        latestDate = timeProvider.UtcNow > latestDate ? timeProvider.UtcNow : latestDate;
                        break;

                    case FileOperation.GoBack:
                        timeProvider.UtcNow -= FuzzReader.Pick(ClockChanges, argument);
                        break;

                    case FileOperation.Flush:
                        Wait(provider.FlushAsync());
                        break;

                    case FileOperation.Restart:
                        // A new provider does not know the period of the previous one, so the clock cannot be late
                        provider.Dispose();
                        timeProvider.UtcNow = latestDate;
                        provider = new FileLoggerProvider(options, timeProvider);
                        break;

                    case FileOperation.CreateOtherFile:
                        // The names are close to the ones of the provider
                        var name = "app-" + FuzzReader.Pick(["worker-2024-01-02.log", "2024-01-02_1.log", "2024-01-02.txt", "2024-01-02.log.bak", "2024-99-99.log"], argument);
                        File.WriteAllText(Path.Combine(directory, name), "other");
                        otherFiles.Add(name);
                        break;
                }
            }
        }
        finally
        {
            provider.Dispose();
        }

        AssertFiles(directory, options, messages, otherFiles);

        void Log(int length)
        {
            var message = messages.Count.ToString(CultureInfo.InvariantCulture) + ":" + new string('x', length);
            messages.Add(message);
            provider.CreateLogger("category").Log(LogLevel.Information, default, message, exception: null, (state, _) => state);
        }
    }

    private static void AssertFiles(string directory, FileLoggerOptions options, List<string> messages, HashSet<string> otherFiles)
    {
        var names = Directory.GetFiles(directory).Select(path => Path.GetFileName(path)).ToArray();
        FuzzAssert.Equal(otherFiles.Count, names.Count(otherFiles.Contains), "A file that the provider did not create was deleted");

        // The name without its extensions, as a text file has the same name once it is compressed
        var logFiles = names.Where(name => !otherFiles.Contains(name)).OrderBy(name => name[..name.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal).ToArray();
        FuzzAssert.True(options.MaxRetainedFiles is not { } maxFiles || logFiles.Length <= maxFiles, $"{logFiles.Length} files remain with a limit of {options.MaxRetainedFiles}");

        var lines = new List<string>();
        foreach (var name in logFiles)
        {
            var fileLines = ReadLines(Path.Combine(directory, name));
            if (options is { Compression: LogFileCompression.None, MaxFileSizeInBytes: { } maxSize } && fileLines.Length > 1)
            {
                var size = new FileInfo(Path.Combine(directory, name)).Length;
                FuzzAssert.True(size <= maxSize, $"{name} has {size} bytes with a limit of {maxSize}");
            }

            lines.AddRange(fileLines);
        }

        FuzzAssert.True(options.MaxRetainedFiles is not null || lines.Count == messages.Count, $"The files have {lines.Count} messages, and {messages.Count} were logged");
        FuzzAssert.True(messages.TakeLast(lines.Count).SequenceEqual(lines, StringComparer.Ordinal), "The files do not contain the last messages in the order they were logged");
    }

    private static string[] ReadLines(string path)
    {
        using var stream = File.OpenRead(path);
        using Stream content = Path.GetExtension(path) switch
        {
            ".gz" => new GZipStream(stream, CompressionMode.Decompress),
            ".br" => new BrotliStream(stream, CompressionMode.Decompress),
            _ => stream,
        };
        using var reader = new StreamReader(content);
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private static void Wait(Task task) => task.GetAwaiter().GetResult();

    internal static IEnumerable<(string Name, byte[] Data)> GetFilesSeeds()
    {
        const byte Log = (byte)FileOperation.Log;
        const byte LogMany = (byte)FileOperation.LogMany;
        const byte Advance = (byte)FileOperation.Advance;
        const byte GoBack = (byte)FileOperation.GoBack;
        const byte Flush = (byte)FileOperation.Flush;
        const byte Restart = (byte)FileOperation.Restart;
        const byte Other = (byte)FileOperation.CreateOtherFile;

        // Scenarios of FileLoggerProviderTests
        yield return ("one-file", [0, 0, 0, 0, 0, Log, 5, Log, 200]);
        yield return ("size-and-retention", [2, 1, 2, 0, 0, LogMany, 9, Restart, 0, LogMany, 9]);
        yield return ("size-and-retention-gzip", [2, 1, 2, 1, 0, LogMany, 9, Restart, 0, LogMany, 9]);
        yield return ("size-and-retention-on-roll", [2, 1, 2, 2, 0, LogMany, 9, Restart, 0, LogMany, 9]);
        yield return ("hourly", [1, 0, 0, 3, 0, Log, 1, Advance, 1, Log, 1, Advance, 1, Log, 1, Advance, 2, Log, 1]);
        yield return ("monthly", [3, 3, 3, 0, 1, LogMany, 9, Advance, 3, LogMany, 9, Advance, 3, LogMany, 9]);
        yield return ("clock-going-back", [2, 2, 0, 0, 0, Log, 1, GoBack, 3, LogMany, 9, Advance, 3, Advance, 2, Log, 1]);
        yield return ("append", [2, 2, 0, 0, 1, LogMany, 9, Restart, 0, Log, 1, Flush, 0, Restart, 0, Log, 1]);
        yield return ("append-on-roll", [2, 3, 2, 2, 1, LogMany, 15, Restart, 0, LogMany, 15, Restart, 0, Log, 1]);
        yield return ("other-files", [2, 1, 1, 0, 0, Other, 0, Other, 1, Other, 2, Other, 3, Other, 4, LogMany, 9]);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
