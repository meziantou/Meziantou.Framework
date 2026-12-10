using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Meziantou.Framework;
using Meziantou.Framework.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Meziantou.Xunit;
using Microsoft.Extensions.Time.Testing;

#pragma warning disable CA1848 // Use the LoggerMessage delegates

namespace Meziantou.Extensions.Logging.FileLogger.Tests;

public sealed class FileLoggerProviderTests
{
    private static readonly DateTimeOffset StartDate = new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public async Task ReadmeExample_Usage()
    {
        #region FileLogger_Usage
        var logsDirectory = Directory.CreateTempSubdirectory("logs").FullName;
        await using var provider = new FileLoggerProvider(logsDirectory);

        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var logger = loggerFactory.CreateLogger("Sample");

        logger.LogInformation("Hello from file logger");

        // Wait for the background thread to write the pending messages
        await provider.FlushAsync();

        var logFilePath = provider.LogFilePath;
        Assert.NotNull(logFilePath);
        Assert.StartsWith(logsDirectory, logFilePath);
        #endregion

        Assert.Contains("[INFO] [Sample] Hello from file logger", await ReadLogFileAsync(logFilePath));
        await provider.DisposeAsync();
        Directory.Delete(logsDirectory, recursive: true);
    }

    [Fact]
    public async Task ReadmeExample_Append()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath };

        #region FileLogger_Append
        options.Append = true;
        options.RollInterval = RollInterval.Daily;
        options.IncludeProcessIdInFileName = false; // Required to reuse the file after a restart
        #endregion

        for (var i = 0; i < 2; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Run {Index}", i);
        }

        Assert.Equal(["2024-01-02.log"], GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task ReadmeExample_Compression()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath, RollInterval = RollInterval.Daily, IncludeProcessIdInFileName = false };

        #region FileLogger_Compression
        options.Compression = LogFileCompression.GZip;      // GZip, Brotli, or Zstandard (.NET 11+)
        options.CompressionLevel = CompressionLevel.SmallestSize;
        options.CompressionMode = LogFileCompressionMode.Continuous;
        #endregion

        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            provider.CreateLogger("Test").LogInformation("Compressed message");
        }

        Assert.Equal(["2024-01-02.log.gz"], GetFileNames(tempDirectory));
        var content = await ReadCompressedFileAsync(Path.Combine(tempDirectory.FullPath, "2024-01-02.log.gz"), LogFileCompression.GZip);
        Assert.Contains("Compressed message", content);
    }

    [Fact]
    public async Task ReadmeExample_UnixCreateMode()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath };

        #region FileLogger_UnixCreateMode
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        #endregion

        await using var provider = new FileLoggerProvider(options);
        provider.CreateLogger("Test").LogInformation("Sensitive message");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.LogFilePath);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(provider.LogFilePath));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadmeExample_UntrustedData(bool escapeControlCharacters)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            EscapeControlCharacters = escapeControlCharacters,
        });
        var logger = provider.CreateLogger("Sample");

        #region FileLogger_UntrustedData
        logger.LogInformation("User said: {Text}", "hello\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded");
        #endregion

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var content = await ReadLogFileAsync(provider.LogFilePath);
        if (escapeControlCharacters)
        {
            Assert.Contains("User said: hello\\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded", content);
        }
        else
        {
            Assert.Contains("User said: hello\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded", content);
        }
    }

    [Fact]
    public async Task DocumentationExample_RollingAndRetention()
    {
        #region FileLogger_RollingAndRetention
        var logsDirectory = Directory.CreateTempSubdirectory("logs").FullName;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var options = new FileLoggerOptions
        {
            Directory = logsDirectory,
            FileNamePrefix = "app-",
            RollInterval = RollInterval.Daily,
            MaxRetainedFiles = 2,
            IncludeProcessIdInFileName = false,
        };

        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            var logger = provider.CreateLogger("Sample");
            for (var day = 0; day < 3; day++)
            {
                logger.LogInformation("Day {Day}", day);
                timeProvider.Advance(TimeSpan.FromDays(1));
            }
        }

        // One file per day; the file of the first day was deleted when the third one was created
        var fileNames = Directory.GetFiles(logsDirectory).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["app-2024-01-03.log", "app-2024-01-04.log"], fileNames);
        #endregion

        Directory.Delete(logsDirectory, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_SimpleFormat()
    {
        #region FileLogger_SimpleFormat
        var logsDirectory = Directory.CreateTempSubdirectory("logs").FullName;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var options = new FileLoggerOptions
        {
            Directory = logsDirectory,
            IncludeScopes = true,
            IncludeEventId = true,
            UseShortCategoryName = true,
        };

        string? logFilePath;
        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
            var logger = loggerFactory.CreateLogger("Sample.Program");
            using (logger.BeginScope("Request {RequestId}", 42))
            {
                logger.LogWarning(new EventId(7, "Retry"), "Retrying {Url}", "https://example.com");
            }

            logFilePath = provider.LogFilePath;
        }

        // Disposing the provider writes the pending messages and closes the file
        Assert.NotNull(logFilePath);
        Assert.Equal(["[2024-01-02 03:04:05.000] [WARN] [Program] [EventId:7:Retry] => Request 42 Retrying https://example.com"], File.ReadAllLines(logFilePath));
        #endregion

        Directory.Delete(logsDirectory, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_JsonFormat()
    {
        #region FileLogger_JsonFormat
        var logsDirectory = Directory.CreateTempSubdirectory("logs").FullName;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var options = new FileLoggerOptions
        {
            Directory = logsDirectory,
            FormatterName = FileFormatterNames.Json,
            IncludeScopes = true,
        };

        string? logFilePath;
        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            var logger = provider.CreateLogger("Sample.Program");
            using (logger.BeginScope("Request {RequestId}", 42))
            {
                logger.LogInformation("Hello {Name}", "world");
            }

            logFilePath = provider.LogFilePath;
        }

        Assert.NotNull(logFilePath);
        Assert.Equal(["""{"Timestamp":"2024-01-02 03:04:05.000","LogLevel":"INFO","Category":"Sample.Program","Message":"Hello world","State":{"Name":"world","{OriginalFormat}":"Hello {Name}"},"Scopes":[{"Message":"Request 42","RequestId":42,"{OriginalFormat}":"Request {RequestId}"}]}"""], File.ReadAllLines(logFilePath));
        #endregion

        Directory.Delete(logsDirectory, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_Queue()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath };

        #region FileLogger_Queue
        options.MaxQueueLength = 10_000;
        options.QueueFullMode = FileLoggerQueueFullMode.DropOldest; // Never block the threads that log
        options.FlushInterval = TimeSpan.FromSeconds(5);
        #endregion

        await using var provider = new FileLoggerProvider(options);
        provider.CreateLogger("Test").LogInformation("Queued message");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Queued message", await ReadLogFileAsync(provider.LogFilePath));
    }

    [Fact]
    public async Task WritesLogToFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var provider = new FileLoggerProvider(tempDirectory);

        try
        {
            var logger = provider.CreateLogger("Test.Namespace.Category");

            logger.LogInformation("Hello from test");
            provider.Dispose();

            var logFilePath = provider.LogFilePath;
            Assert.True(File.Exists(logFilePath));

            var content = await File.ReadAllTextAsync(logFilePath);
            Assert.Contains("Hello from test", content);
            Assert.Contains("[INFO]", content);
            Assert.Contains("[Test.Namespace.Category]", content);
        }
        finally
        {
            provider.Dispose();
        }
    }

    [Fact]
    public async Task WritesExceptionToFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(tempDirectory);
        var logger = provider.CreateLogger("Test");

        logger.LogError(new InvalidOperationException("Sample exception"), "Something failed");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Contains("[FAIL]", content);
        Assert.Contains("Something failed", content);
        Assert.Contains(nameof(InvalidOperationException), content);
        Assert.Contains("Sample exception", content);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public async Task EscapeControlCharacters(bool escapeControlCharacters, int expectedLineCount)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            EscapeControlCharacters = escapeControlCharacters,
        });

        // A value coming from an untrusted source, shaped like a complete log entry
        provider.CreateLogger("Test").LogInformation(
            "User said: {Text}",
            "hello\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);

        // Split on the line ending characters rather than on Environment.NewLine: the point of the test is the raw
        // '\n' coming from the message, and on Windows that one is not the separator the entries are written with.
        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(expectedLineCount, lines);

        if (escapeControlCharacters)
        {
            Assert.Contains(@"hello\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded", lines[0]);
        }
        else
        {
            // The default behavior: the forged entry is indistinguishable from a real one
            Assert.Equal("[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded", lines[1]);
        }
    }

    [Fact]
    public async Task EscapeControlCharactersKeepsTheExceptionOnTheSameLine()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            EscapeControlCharacters = true,
        });

        provider.CreateLogger("Test").LogError(new InvalidOperationException("Sample exception"), "Something failed");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        var lines = content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(1, lines);
        Assert.Contains("Something failed", lines[0]);
        Assert.Contains(nameof(InvalidOperationException), lines[0]);
    }

    [Fact]
    public async Task UseShortCategoryName()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, UseShortCategoryName = true });
        provider.CreateLogger("Test.Namespace.Category").LogInformation("Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Contains("[Category]", content);
        Assert.DoesNotContain("Test.Namespace", content);
    }

    [Fact]
    public async Task MinLevelFiltersMessages()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, MinLevel = LogLevel.Warning });
        var logger = provider.CreateLogger("Test");

        Assert.False(logger.IsEnabled(LogLevel.Information));
        Assert.True(logger.IsEnabled(LogLevel.Warning));

        logger.LogInformation("ignored message");
        logger.LogWarning("kept message");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.DoesNotContain("ignored message", content);
        Assert.Contains("kept message", content);
    }

    [Fact]
    public async Task IncludeScopes()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, IncludeScopes = true });
        using var loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        var logger = loggerFactory.CreateLogger("Test");

        using (logger.BeginScope("OuterScope"))
        using (logger.BeginScope("InnerScope"))
        {
            logger.LogInformation("Hello");
        }

        logger.LogInformation("Outside");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var lines = (await ReadLogFileAsync(provider.LogFilePath)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("=> OuterScope => InnerScope Hello", lines[0]);
        Assert.DoesNotContain("=>", lines[1]);
    }

    [Fact]
    public async Task SetScopeProviderUpdatesExistingAndNewLoggers()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, IncludeScopes = true });
        var loggerCreatedBeforeSet = provider.CreateLogger("before");

        var scopeProvider = new LoggerExternalScopeProvider();
        ((ISupportExternalScope)provider).SetScopeProvider(scopeProvider);

        var loggerCreatedAfterSet = provider.CreateLogger("after");

        using (scopeProvider.Push("external scope"))
        {
            loggerCreatedBeforeSet.LogInformation("Test");
            loggerCreatedAfterSet.LogInformation("Test");
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var lines = (await ReadLogFileAsync(provider.LogFilePath)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(2, lines);
        Assert.All(lines, line => Assert.Contains("=> external scope", line));
    }

    [Fact]
    public async Task IncludeEventIdThreadIdAndActivity()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            IncludeEventId = true,
            IncludeThreadId = true,
            IncludeActivityTracking = true,
        });

        using var activitySource = new ActivitySource("Test");
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions { ShouldListenTo = source => source == activitySource });

        using var activity = activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        var threadId = Environment.CurrentManagedThreadId;
        provider.CreateLogger("Test").LogInformation(new EventId(42, "SampleEvent"), "Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Contains("[EventId:42:SampleEvent]", content);
        Assert.Contains($"[ThreadId:{threadId.ToString(CultureInfo.InvariantCulture)}]", content);
        Assert.Contains($"[TraceId:{activity.TraceId.ToHexString()}", content);
    }

    [Fact]
    public async Task JsonFormatter()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            FormatterName = FileFormatterNames.Json,
            IncludeScopes = true,
        });

        using var loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        var logger = loggerFactory.CreateLogger("Test.Category");

        using (logger.BeginScope("Scope1"))
        {
            logger.LogWarning("Hello {Name}", "world");
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        using var document = JsonDocument.Parse(content);
        var root = document.RootElement;
        Assert.Equal("WARN", root.GetProperty("LogLevel").GetString());
        Assert.Equal("Test.Category", root.GetProperty("Category").GetString());
        Assert.Equal("Hello world", root.GetProperty("Message").GetString());
        Assert.Equal("world", root.GetProperty("State").GetProperty("Name").GetString());
        Assert.Equal("Hello {Name}", root.GetProperty("State").GetProperty("{OriginalFormat}").GetString());
        Assert.Equal("Scope1", root.GetProperty("Scopes")[0].GetString());
    }

    [Fact]
    public async Task JsonFormatterOmitsTheTimestampWhenTheFormatIsNull()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            FormatterName = FileFormatterNames.Json,
            TimestampFormat = null,
        });

        provider.CreateLogger("Test").LogInformation("Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        using var document = JsonDocument.Parse(content);
        Assert.False(document.RootElement.TryGetProperty("Timestamp", out _));
        Assert.Equal("Hello", document.RootElement.GetProperty("Message").GetString());
    }

    [Fact]
    public async Task JsonFormatterWritesIndependentEntries()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            FormatterName = FileFormatterNames.Json,
        });

        var logger = provider.CreateLogger("Test");

        // The first entry is too big to be cached and the next ones are short, so a buffer that is
        // not reset between the entries would leak the previous content
        string[] messages = [new('a', 5000), "short", new('b', 100), "x"];
        foreach (var message in messages)
        {
            logger.LogInformation("{Message}", message);
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var lines = (await ReadLogFileAsync(provider.LogFilePath)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(messages.Length, lines);
        for (var i = 0; i < messages.Length; i++)
        {
            using var document = JsonDocument.Parse(lines[i]);
            Assert.Equal(messages[i], document.RootElement.GetProperty("Message").GetString());
        }
    }

    [Fact]
    public void JsonFormatterWritesConsecutiveEntriesOnTheSameThread()
    {
        var timestamp = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 678, TimeSpan.Zero);
        var options = new FileLoggerOptions { IncludeEventId = true };
        KeyValuePair<string, object?>[] state = [new("Id", 42), new("Name", "a\"b")];

        // The first entry fills the buffer that is cached for the thread, the next ones reuse it
        string[] messages = ["first", new('x', 3000), "third", "first"];
        var outputs = messages.Select(message =>
        {
            var logEntry = new LogEntry<KeyValuePair<string, object?>[]>(LogLevel.Warning, "Test.Category", new EventId(7, "Event"), state, exception: null, (_, _) => message);
            using var textWriter = new StringWriter(CultureInfo.InvariantCulture);
            JsonFileFormatter.Instance.Write(in logEntry, timestamp, options, scopeProvider: null, textWriter);
            return textWriter.ToString();
        }).ToArray();

        for (var i = 0; i < messages.Length; i++)
        {
            Assert.Equal("{\"Timestamp\":\"2024-01-02 03:04:05.678\",\"LogLevel\":\"WARN\",\"Category\":\"Test.Category\",\"EventId\":7,\"EventName\":\"Event\",\"Message\":\"" + messages[i] + "\",\"State\":{\"Id\":42,\"Name\":\"a\\u0022b\"}}", outputs[i]);
        }
    }

    [Fact]
    public void FormattersWriteTimestampsLongerThanTheStackBuffer()
    {
        var timestamp = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(2));
        var options = new FileLoggerOptions { TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz' is a timestamp that is written in a format longer than 64 characters'" };
        var expected = timestamp.ToString(options.TimestampFormat, CultureInfo.InvariantCulture);
        Assert.HasCountGreaterThan(64, expected);

        var logEntry = new LogEntry<string>(LogLevel.Information, "Test", default, "Hello", exception: null, (state, _) => state);

        using var simpleWriter = new StringWriter(CultureInfo.InvariantCulture);
        SimpleFileFormatter.Instance.Write(in logEntry, timestamp, options, scopeProvider: null, simpleWriter);
        Assert.Equal("[" + expected + "] [INFO] [Test] Hello", simpleWriter.ToString());

        using var jsonWriter = new StringWriter(CultureInfo.InvariantCulture);
        JsonFileFormatter.Instance.Write(in logEntry, timestamp, options, scopeProvider: null, jsonWriter);
        using var document = JsonDocument.Parse(jsonWriter.ToString());
        Assert.Equal(expected, document.RootElement.GetProperty("Timestamp").GetString());
    }

    [Fact]
    public async Task CustomFormatter()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, Formatter = new UppercaseFileFormatter() });
        provider.CreateLogger("Test").LogInformation("Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Equal("HELLO", content.Trim());
    }

    [Fact]
    public async Task FileFormatter_Example()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath };

        #region FileLogger_CustomFormatter
        options.Formatter = new CsvFileFormatter();
        #endregion

        await using var provider = new FileLoggerProvider(options);
        provider.CreateLogger("Test").LogWarning("Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Equal("Warning,Hello", content.Trim());
    }

    [Fact]
    public async Task RollFileOnMaxFileSize()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            MaxFileSizeInBytes = 200,
            TimestampFormat = null,
            IncludeCategory = false,
            IncludeLogLevel = false,
        });

        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 20; i++)
        {
            logger.LogInformation("Message {Index} ..........", i);
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var files = Directory.GetFiles(tempDirectory.FullPath);
        var fileCount = files.Length;
        Assert.True(fileCount > 1, $"Expected multiple log files, got {fileCount}");
        foreach (var file in files)
        {
            Assert.True(new FileInfo(file).Length <= 200, "A log file is bigger than the maximum size");
        }
    }

    [Fact]
    public async Task RollFileOnInterval()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, RollInterval = RollInterval.Daily }, timeProvider);
        var logger = provider.CreateLogger("Test");

        logger.LogInformation("First day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var firstFile = provider.LogFilePath;

        timeProvider.Advance(TimeSpan.FromDays(1));
        logger.LogInformation("Second day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var secondFile = provider.LogFilePath;

        Assert.NotEqual(firstFile, secondFile);
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal($"2024-01-02-{pid}.log", Path.GetFileName(firstFile));
        Assert.Equal($"2024-01-03-{pid}.log", Path.GetFileName(secondFile));
        Assert.Contains("First day", await ReadLogFileAsync(firstFile));
        Assert.Contains("Second day", await ReadLogFileAsync(secondFile));
    }

    [Fact]
    public async Task MaxRetainedFiles()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            MaxRetainedFiles = 2,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 5; i++)
        {
            logger.LogInformation("Day {Index}", i);
            await provider.FlushAsync(TestContext.Current.CancellationToken);

            // Assert on every day, so a failure tells which write did not reach the file
            Assert.Equal(GetExpectedRetainedFileNames(i, maxRetainedFiles: 2, extension: ".log"), GetFileNames(tempDirectory), $"Day {i}, current file: {Path.GetFileName(provider.LogFilePath)}");
            timeProvider.Advance(TimeSpan.FromDays(1));
        }
    }

    [Fact]
    public async Task RetentionPolicyKeepsTheFilesOfTheOtherProcesses()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);

        // Log files that another process is writing in the same directory. They are older than the
        // files of this process, so the retention policy would delete them first if it considered them
        var otherProcessId = (Environment.ProcessId + 1).ToString(CultureInfo.InvariantCulture);
        string[] otherProcessFiles = [$"2024-01-01-{otherProcessId}.log", $"2024-01-01-{otherProcessId}_001.log"];
        foreach (var fileName in otherProcessFiles)
        {
            await File.WriteAllTextAsync(Path.Combine(tempDirectory.FullPath, fileName), "other process", TestContext.Current.CancellationToken);
        }

        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            MaxRetainedFiles = 2,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 5; i++)
        {
            logger.LogInformation("Day {Index}", i);
            await provider.FlushAsync(TestContext.Current.CancellationToken);
            timeProvider.Advance(TimeSpan.FromDays(1));
        }

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([.. otherProcessFiles, $"2024-01-05-{pid}.log", $"2024-01-06-{pid}.log"], GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task CompressOnRoll()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            Compression = LogFileCompression.GZip,
            CompressionMode = LogFileCompressionMode.OnRoll,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        logger.LogInformation("First day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        timeProvider.Advance(TimeSpan.FromDays(1));
        logger.LogInformation("Second day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        var files = GetFileNames(tempDirectory);
        Assert.Equal([$"2024-01-02-{pid}.log.gz", $"2024-01-03-{pid}.log"], files);

        // The current file is not compressed
        Assert.Contains("Second day", await ReadLogFileAsync(provider.LogFilePath));
        Assert.Contains("First day", await ReadCompressedFileAsync(Path.Combine(tempDirectory.FullPath, files[0]), LogFileCompression.GZip));
    }

    [Fact]
    public async Task CompressOnRollKeepsEveryCompressedFileOfTheDay()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(CreateSizeRollCompressOnRollOptions(tempDirectory), timeProvider);

        // Every message fills a file, so each one rolls the file of the same day and compresses it
        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 5; i++)
        {
            logger.LogInformation("Message {Index} ................................................................................", i);
            await provider.FlushAsync(TestContext.Current.CancellationToken);
        }

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(
            [$"2024-01-02-{pid}.log.gz", $"2024-01-02-{pid}_001.log.gz", $"2024-01-02-{pid}_002.log.gz", $"2024-01-02-{pid}_003.log.gz", $"2024-01-02-{pid}_004.log"],
            GetFileNames(tempDirectory));
        Assert.Equal(["Message 0", "Message 1", "Message 2", "Message 3", "Message 4"], await ReadMessagesAsync(tempDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompressOnRollKeepsTheCompressedFilesOfThePreviousRun(bool append)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);

        // Without the process id, the second run computes the names of the files of the first run
        var options = CreateSizeRollCompressOnRollOptions(tempDirectory);
        options.IncludeProcessIdInFileName = false;
        options.Append = append;

        for (var run = 0; run < 2; run++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            var logger = provider.CreateLogger("Test");
            for (var i = 0; i < 2; i++)
            {
                logger.LogInformation("Message {Index} ................................................................................", (run * 2) + i);
                await provider.FlushAsync(TestContext.Current.CancellationToken);
            }
        }

        // The file being written when a run stops is not rolled, so it is not compressed
        string[] expectedFileNames = append
            ? ["2024-01-02.log.gz", "2024-01-02_001.log.gz", "2024-01-02_002.log.gz", "2024-01-02_003.log"]
            : ["2024-01-02.log.gz", "2024-01-02_001.log", "2024-01-02_002.log.gz", "2024-01-02_003.log"];
        Assert.Equal(expectedFileNames, GetFileNames(tempDirectory));
        Assert.Equal(["Message 0", "Message 1", "Message 2", "Message 3"], await ReadMessagesAsync(tempDirectory));
    }

    [Fact]
    public async Task CompressOnRollKeepsACompressedFileCreatedWhileTheFileIsWritten()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            Compression = LogFileCompression.GZip,
            CompressionMode = LogFileCompressionMode.OnRoll,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        logger.LogInformation("First day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        // The compressed file appears after the name of the current file was chosen, for instance created by another process
        var firstFilePath = provider.LogFilePath;
        Assert.NotNull(firstFilePath);
        var compressedFilePath = firstFilePath + ".gz";
        await File.WriteAllTextAsync(compressedFilePath, "Existing compressed file", TestContext.Current.CancellationToken);

        timeProvider.Advance(TimeSpan.FromDays(1));
        logger.LogInformation("Second day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        // The roll keeps the plain text file instead of overwriting the compressed file
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([$"2024-01-02-{pid}.log", $"2024-01-02-{pid}.log.gz", $"2024-01-03-{pid}.log"], GetFileNames(tempDirectory));
        Assert.Equal("Existing compressed file", await File.ReadAllTextAsync(compressedFilePath, TestContext.Current.CancellationToken));
        Assert.Contains("First day", await ReadLogFileAsync(firstFilePath));
        Assert.Contains("Second day", await ReadLogFileAsync(provider.LogFilePath));
    }

    private static FileLoggerOptions CreateSizeRollCompressOnRollOptions(TemporaryDirectory directory)
    {
        return new FileLoggerOptions
        {
            Directory = directory.FullPath,
            RollInterval = RollInterval.Daily,
            MaxFileSizeInBytes = 100,
            Compression = LogFileCompression.GZip,
            CompressionMode = LogFileCompressionMode.OnRoll,
            TimestampFormat = null,
            IncludeCategory = false,
            IncludeLogLevel = false,
        };
    }

    /// <summary>Reads the log files in chronological order, and returns the "Message {Index}" part of every line.</summary>
    private static async Task<string[]> ReadMessagesAsync(TemporaryDirectory directory)
    {
        var messages = new List<string>();
        foreach (var fileName in GetFileNames(directory))
        {
            var path = Path.Combine(directory.FullPath, fileName);
            var content = fileName.EndsWith(".gz", StringComparison.Ordinal) ? await ReadCompressedFileAsync(path, LogFileCompression.GZip) : await ReadLogFileAsync(path);
            messages.AddRange(content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line => line[..line.IndexOf(" .", StringComparison.Ordinal)]));
        }

        return [.. messages];
    }

    [Theory]
    [InlineData(LogFileCompression.GZip, ".gz")]
    [InlineData(LogFileCompression.Brotli, ".br")]
#if NET11_0_OR_GREATER
    [InlineData(LogFileCompression.Zstandard, ".zst")]
#endif
    public async Task CompressWhileWriting(LogFileCompression compression, string extension)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

        await using (var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            Compression = compression,
        }, timeProvider))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("First day");
            await provider.FlushAsync(TestContext.Current.CancellationToken);

            timeProvider.Advance(TimeSpan.FromDays(1));
            logger.LogInformation("Second day");
        }

        var files = GetFileNames(tempDirectory);
        Assert.Equal([$"2024-01-02-{pid}.log{extension}", $"2024-01-03-{pid}.log{extension}"], files);
        Assert.Contains("First day", await ReadCompressedFileAsync(Path.Combine(tempDirectory.FullPath, files[0]), compression));
        Assert.Contains("Second day", await ReadCompressedFileAsync(Path.Combine(tempDirectory.FullPath, files[1]), compression));
    }

    [Fact]
    public async Task CompressWhileWritingUsesTheCompressionLevel()
    {
        var uncompressedSize = await GetLogFileSizeAsync(CompressionLevel.NoCompression);
        var compressedSize = await GetLogFileSizeAsync(CompressionLevel.SmallestSize);
        Assert.True(compressedSize < uncompressedSize, $"The file compressed with SmallestSize ({compressedSize} bytes) is not smaller than the one written with NoCompression ({uncompressedSize} bytes)");

        static async Task<long> GetLogFileSizeAsync(CompressionLevel level)
        {
            using var tempDirectory = TemporaryDirectory.Create();
            await using (var provider = new FileLoggerProvider(new FileLoggerOptions
            {
                Directory = tempDirectory.FullPath,
                Compression = LogFileCompression.GZip,
                CompressionLevel = level,
            }))
            {
                var logger = provider.CreateLogger("Test");
                for (var i = 0; i < 200; i++)
                {
                    logger.LogInformation("A very repetitive message that should compress very well");
                }
            }

            return new FileInfo(Directory.GetFiles(tempDirectory.FullPath).Single()).Length;
        }
    }

    [Fact]
    public async Task CompressWhileWritingIgnoresAppend()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            Append = true,
            Compression = LogFileCompression.GZip,
        };

        for (var i = 0; i < 2; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Run {Index}", i);
        }

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([$"2024-01-02-{pid}.log.gz", $"2024-01-02-{pid}_001.log.gz"], GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task MessagesAreWrittenToTheFileOfTheTimeTheyWereLogged()
    {
        using var tempDirectory = TemporaryDirectory.Create();

        // The provider is created and the message is logged on the current thread, so the time provider
        // reports a later time to the background thread that writes the messages to the file
        var timeProvider = new ThreadDependentTimeProvider(StartDate, TimeSpan.FromDays(1));
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
        }, timeProvider);

        provider.CreateLogger("Test").LogInformation("First day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([$"2024-01-02-{pid}.log"], GetFileNames(tempDirectory));
        Assert.Contains("First day", await ReadLogFileAsync(Path.Combine(tempDirectory.FullPath, $"2024-01-02-{pid}.log")));
    }

    [Fact]
    public async Task CompressedFilesAreDeletedByTheRetentionPolicy()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            Compression = LogFileCompression.GZip,
            MaxRetainedFiles = 2,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 5; i++)
        {
            logger.LogInformation("Day {Index}", i);
            await provider.FlushAsync(TestContext.Current.CancellationToken);

            // Assert on every day, so a failure tells which write did not reach the file
            Assert.Equal(GetExpectedRetainedFileNames(i, maxRetainedFiles: 2, extension: ".log.gz"), GetFileNames(tempDirectory), $"Day {i}, current file: {Path.GetFileName(provider.LogFilePath)}");
            timeProvider.Advance(TimeSpan.FromDays(1));
        }
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task UnixCreateModeIsAppliedToTheLogFiles()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            RollInterval = RollInterval.Daily,
            Compression = LogFileCompression.GZip,
            CompressionMode = LogFileCompressionMode.OnRoll,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        logger.LogInformation("First day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        // Roll, so the file created by the compression is checked too
        timeProvider.Advance(TimeSpan.FromDays(1));
        logger.LogInformation("Second day");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        var files = new DirectoryInfo(tempDirectory.FullPath).GetFiles();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.FullName));
        }
    }

    [Fact]
    public async Task TwoProvidersUseDifferentFiles()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider1 = new FileLoggerProvider(tempDirectory.FullPath, timeProvider);
        await using var provider2 = new FileLoggerProvider(tempDirectory.FullPath, timeProvider);

        provider1.CreateLogger("Test").LogInformation("From first provider");
        provider2.CreateLogger("Test").LogInformation("From second provider");
        await provider1.FlushAsync(TestContext.Current.CancellationToken);
        await provider2.FlushAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(provider1.LogFilePath, provider2.LogFilePath);
        Assert.Contains("From first provider", await ReadLogFileAsync(provider1.LogFilePath));
        Assert.Contains("From second provider", await ReadLogFileAsync(provider2.LogFilePath));
    }

    [Fact]
    public async Task AppendToExistingFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath, Append = true, RollInterval = RollInterval.Daily };

        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            provider.CreateLogger("Test").LogInformation("First run");
        }

        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            provider.CreateLogger("Test").LogInformation("Second run");
        }

        var files = Directory.GetFiles(tempDirectory.FullPath);
        var file = Assert.Single(files);
        var content = await ReadLogFileAsync(file);
        Assert.Contains("First run", content);
        Assert.Contains("Second run", content);
    }

    [Fact]
    public async Task AppendReusesTheFileAcrossRestartsWhenTheNameIsStable()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);

        // The process id is what changes between two runs, so the name is only stable without it
        var options = new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            Append = true,
            RollInterval = RollInterval.Daily,
            IncludeProcessIdInFileName = false,
        };

        for (var i = 0; i < 3; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Run {Index}", i);
        }

        Assert.Equal(["2024-01-02.log"], GetFileNames(tempDirectory));
        var content = await File.ReadAllTextAsync(Path.Combine(tempDirectory.FullPath, "2024-01-02.log"), TestContext.Current.CancellationToken);
        Assert.Contains("Run 0", content);
        Assert.Contains("Run 2", content);
    }

    [Fact]
    public async Task AppendCreatesANewFileOnEveryStartWithTheDefaultFileName()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);

        // RollInterval.None puts the seconds in the name and the process id is included by default,
        // so Append cannot find a file to reuse. This pins the behavior documented on the option
        var options = new FileLoggerOptions { Directory = tempDirectory.FullPath, Append = true };

        for (var i = 0; i < 3; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Run {Index}", i);
            timeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(
            [$"2024-01-02-03-04-05-{pid}.log", $"2024-01-02-03-04-06-{pid}.log", $"2024-01-02-03-04-07-{pid}.log"],
            GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task AppendDoesNotReuseAFullFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            Append = true,
            RollInterval = RollInterval.Daily,
            MaxFileSizeInBytes = 100,
            TimestampFormat = null,
            IncludeCategory = false,
            IncludeLogLevel = false,
        };

        for (var i = 0; i < 3; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Message .............................................................................");
        }

        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([$"2024-01-02-{pid}.log", $"2024-01-02-{pid}_001.log", $"2024-01-02-{pid}_002.log"], GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task FlushAsyncWritesPendingMessages()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, FlushInterval = TimeSpan.FromHours(1) });
        provider.CreateLogger("Test").LogInformation("Hello");

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Hello", await ReadLogFileAsync(provider.LogFilePath));
    }

    [Fact]
    public async Task WaitQueueFullModeDoesNotDropMessages()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            MaxQueueLength = 1,
            QueueFullMode = FileLoggerQueueFullMode.Wait,
            TimestampFormat = null,
            IncludeLogLevel = false,
            IncludeCategory = false,
        });

        const int ThreadCount = 8;
        const int MessagesPerThread = 500;

        var logger = provider.CreateLogger("Test");

        // Dedicated threads, so the producers cannot starve the thread pool the writer runs on
        await Task.WhenAll(Enumerable.Range(0, ThreadCount).Select(_ => Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < MessagesPerThread; i++)
                {
                    logger.LogInformation("Message");
                }
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        await provider.DisposeAsync();

        var lines = await File.ReadAllLinesAsync(provider.LogFilePath!, TestContext.Current.CancellationToken);
        Assert.HasCount(ThreadCount * MessagesPerThread, lines);
    }

    [Theory]
    [InlineData(FileLoggerQueueFullMode.Wait)]
    [InlineData(FileLoggerQueueFullMode.DropWrite)]
    [InlineData(FileLoggerQueueFullMode.DropOldest)]
    public async Task FlushAsyncCompletesWhenTheQueueIsSaturated(FileLoggerQueueFullMode queueFullMode)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            MaxQueueLength = 1,
            QueueFullMode = queueFullMode,
            FlushInterval = TimeSpan.FromHours(1),
            TimestampFormat = null,
            IncludeLogLevel = false,
            IncludeCategory = false,
        });

        var logger = provider.CreateLogger("Test");
        using var stop = new CancellationTokenSource();
        var producers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
            () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    logger.LogInformation("Message");
                }
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        // The queue is full most of the time, so a flush request that the queue-full policy can
        // discard would leave this loop waiting forever
        for (var i = 0; i < 50; i++)
        {
            await provider.FlushAsync(TestContext.Current.CancellationToken);
        }

        await stop.CancelAsync();
        await Task.WhenAll(producers);

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(0, new FileInfo(provider.LogFilePath!).Length);
    }

    [Fact]
    public async Task DropWriteDoesNotBlock()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            MaxQueueLength = 1,
            QueueFullMode = FileLoggerQueueFullMode.DropWrite,
        });

        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 10_000; i++)
        {
            logger.LogInformation("Message {Index}", i);
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.True(File.Exists(provider.LogFilePath));
    }

    [Fact]
    public async Task DisposeWritesAllPendingMessages()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, FlushInterval = TimeSpan.FromHours(1) });
        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 1000; i++)
        {
            logger.LogInformation("Message {Index}", i);
        }

        await provider.DisposeAsync();
        await provider.DisposeAsync();

        var lines = await File.ReadAllLinesAsync(provider.LogFilePath!, TestContext.Current.CancellationToken);
        Assert.HasCount(1000, lines);
    }

    [Fact]
    public async Task TheWriterDoesNotRunOnTheThreadPool()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new ThreadPoolTrackingTimeProvider();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath }, timeProvider);
        var logger = provider.CreateLogger("Test");

        // The first flush leaves the writer waiting on an empty queue, so the next message resumes it.
        // That resumption is what used to move the loop onto the thread pool
        logger.LogInformation("First");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        timeProvider.RanOnThreadPoolThread.Clear();

        logger.LogInformation("Second");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(timeProvider.RanOnThreadPoolThread);
        Assert.DoesNotContain(true, timeProvider.RanOnThreadPoolThread);
    }

    [Fact]
    public void MissingDirectoryThrows()
    {
        Assert.Throws<InvalidOperationException>(() => new FileLoggerProvider(new FileLoggerOptions()));
    }

    [Fact]
    public async Task AddFileRegistersTheProvider()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddFile(tempDirectory.FullPath, options => options.UseShortCategoryName = true));

        await using (var serviceProvider = services.BuildServiceProvider())
        {
            var logger = serviceProvider.GetRequiredService<ILogger<FileLoggerProviderTests>>();
            using (logger.BeginScope("Scope"))
            {
                logger.LogInformation("Hello from DI");
            }
        }

        var file = Assert.Single(Directory.GetFiles(tempDirectory.FullPath));
        var content = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.Contains("[FileLoggerProviderTests] Hello from DI", content);
    }

    [Fact]
    public async Task AddFileReadsTheConfiguration()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Logging:File:Directory"] = tempDirectory.FullPath,
                ["Logging:File:IncludeEventId"] = "true",
                ["Logging:File:LogLevel:Default"] = "Warning",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.AddConfiguration(configuration.GetSection("Logging"));
            builder.AddFile();
        });

        await using (var serviceProvider = services.BuildServiceProvider())
        {
            var logger = serviceProvider.GetRequiredService<ILogger<FileLoggerProviderTests>>();
            logger.LogInformation("Filtered out by the configuration");
            logger.LogWarning(new EventId(42), "Kept by the configuration");
        }

        var file = Assert.Single(Directory.GetFiles(tempDirectory.FullPath));
        var content = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Filtered out", content);
        Assert.Contains("[EventId:42] Kept by the configuration", content);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WritingResumesAfterTheLogFileCannotBeCreated()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            RollInterval = RollInterval.Daily,
            TimestampFormat = null,
            IncludeLogLevel = false,
            IncludeCategory = false,
        }, timeProvider);

        var logger = provider.CreateLogger("Test");
        logger.LogInformation("Before the failure");
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var firstFilePath = provider.LogFilePath;

        // A read-only directory makes the roll to the next day fail
        SetDirectoryWritable(tempDirectory.FullPath, writable: false);
        try
        {
            timeProvider.Advance(TimeSpan.FromDays(1));
            logger.LogInformation("Lost while the directory is read-only");
            await provider.FlushAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            SetDirectoryWritable(tempDirectory.FullPath, writable: true);
        }

        // The writer waits before creating a new file again
        timeProvider.Advance(TimeSpan.FromMinutes(1));
        logger.LogInformation("After the failure");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(firstFilePath, provider.LogFilePath);
        Assert.Contains("After the failure", await ReadLogFileAsync(provider.LogFilePath));
    }

    private static void SetDirectoryWritable(string path, bool writable)
    {
        if (OperatingSystem.IsWindows())
            return;

        var mode = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        if (writable)
        {
            mode |= UnixFileMode.UserWrite;
        }

        File.SetUnixFileMode(path, mode);
    }

    [Fact]
    public async Task InvalidDirectoryDoesNotThrow()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var filePath = tempDirectory.CreateEmptyFile("file.txt");

        // The directory cannot be created because a file with the same name already exists
        await using var provider = new FileLoggerProvider(filePath.Value);
        provider.CreateLogger("Test").LogInformation("Hello");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Null(provider.LogFilePath);
    }

    /// <summary>A time provider that reports a later time to every thread but the one that created it.</summary>
    private sealed class ThreadDependentTimeProvider(DateTimeOffset now, TimeSpan otherThreadsOffset) : TimeProvider
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;

        public override DateTimeOffset GetUtcNow()
        {
            return Environment.CurrentManagedThreadId == _threadId ? now : now + otherThreadsOffset;
        }
    }

    /// <summary>Gets the files a daily log started on <see cref="StartDate"/> must contain after the given number of days.</summary>
    private static string[] GetExpectedRetainedFileNames(int dayIndex, int maxRetainedFiles, string extension)
    {
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        var firstDay = Math.Max(0, dayIndex - maxRetainedFiles + 1);
        return [.. Enumerable
            .Range(firstDay, dayIndex - firstDay + 1)
            .Select(day => $"{StartDate.AddDays(day):yyyy-MM-dd}-{pid}{extension}")];
    }

    private static string[] GetFileNames(TemporaryDirectory directory)
    {
        return new DirectoryInfo(directory.FullPath).GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<string> ReadCompressedFileAsync(string path, LogFileCompression compression)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using Stream decompressedStream = compression switch
        {
            LogFileCompression.GZip => new GZipStream(stream, CompressionMode.Decompress),
            LogFileCompression.Brotli => new BrotliStream(stream, CompressionMode.Decompress),
#if NET11_0_OR_GREATER
            LogFileCompression.Zstandard => new ZstandardStream(stream, CompressionMode.Decompress),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(compression)),
        };

        using var reader = new StreamReader(decompressedStream);
        return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> ReadLogFileAsync(string? path)
    {
        Assert.NotNull(path);

        // The file is still opened by the provider
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
    }

    private sealed class ThreadPoolTrackingTimeProvider : TimeProvider
    {
        // Only the writer loop reads the timestamps, so this records the kind of thread it runs on
        public ConcurrentQueue<bool> RanOnThreadPoolThread { get; } = new();

        public override long GetTimestamp()
        {
            RanOnThreadPoolThread.Enqueue(Thread.CurrentThread.IsThreadPoolThread);
            return base.GetTimestamp();
        }
    }

    private sealed class UppercaseFileFormatter() : FileFormatter("uppercase")
    {
        public override void Write<TState>(in LogEntry<TState> logEntry, DateTimeOffset timestamp, FileLoggerOptions options, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
        {
            textWriter.Write(logEntry.Formatter(logEntry.State, logEntry.Exception).ToUpperInvariant());
        }
    }

    #region FileFormatter_Example
    internal sealed class CsvFileFormatter() : FileFormatter("csv")
    {
        public override void Write<TState>(in LogEntry<TState> logEntry, DateTimeOffset timestamp, FileLoggerOptions options, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
        {
            textWriter.Write(logEntry.LogLevel);
            textWriter.Write(',');
            textWriter.Write(logEntry.Formatter(logEntry.State, logEntry.Exception));
        }
    }
    #endregion
}
