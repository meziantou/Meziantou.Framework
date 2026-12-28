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
using Microsoft.Extensions.Options;
using Meziantou.Xunit;
using Microsoft.Extensions.Time.Testing;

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

        SetUnixFileMode(path, mode);
    }

    private static void SetUnixFileMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
            return;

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

    [Theory]
    [InlineData(LogFileCompression.None, LogFileCompressionMode.Continuous)]
    [InlineData(LogFileCompression.GZip, LogFileCompressionMode.Continuous)]
    [InlineData(LogFileCompression.GZip, LogFileCompressionMode.OnRoll)]
    public async Task RetentionPolicyWithASizeLimitKeepsTheNewestFiles(LogFileCompression compression, LogFileCompressionMode compressionMode)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxFileSizeInBytes = 10;
        options.MaxRetainedFiles = 3;
        options.Compression = compression;
        options.CompressionMode = compressionMode;

        // Two runs, as the names must also follow the ones of the previous run
        for (var run = 0; run < 2; run++)
        {
            await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate));
            var logger = provider.CreateLogger("Test");
            for (var i = 1; i <= 9; i++)
            {
                // One message per file
                logger.LogInformation("message{Run}{Index}", run, i);
            }
        }

        Assert.Equal(["message17", "message18", "message19"], await ReadAllLinesAsync(tempDirectory));
        Assert.All(GetFileNames(tempDirectory), (fileName, index) => Assert.StartsWith($"2024-01-02_0{15 + index}.log", fileName));
    }

    [Fact]
    public async Task ANewFileFollowsTheLastFileOfThePeriod()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        tempDirectory.CreateEmptyFile("2024-01-01_900.log");
        tempDirectory.CreateEmptyFile("2024-01-02_998.log.zst");
        tempDirectory.CreateEmptyFile("2024-01-02_1.log"); // Not a name of the provider
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxFileSizeInBytes = 1;
        options.MaxRetainedFiles = 2;

        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            var logger = provider.CreateLogger("Test");
            for (var i = 0; i < 3; i++)
            {
                logger.LogInformation("message");
            }
        }

        // The retention policy compares the numbers, so it knows that 1001 follows 999
        Assert.Equal(["2024-01-02_1.log", "2024-01-02_1000.log", "2024-01-02_1001.log"], GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task TwoProvidersWithAppendUseDifferentFiles()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Append = true;

        // The file exists before the providers start, so both try to append to it
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            provider.CreateLogger("Test").LogInformation("previous run");
        }

        await using (var provider1 = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        await using (var provider2 = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            for (var i = 0; i < 3; i++)
            {
                provider1.CreateLogger("Test").LogInformation("first provider {Index}", i);
                await provider1.FlushAsync(TestContext.Current.CancellationToken);
                provider2.CreateLogger("Test").LogInformation("SECOND {Index}", i);
                await provider2.FlushAsync(TestContext.Current.CancellationToken);
            }

            // The other processes can still read the file
            Assert.Contains("first provider 2", await ReadLogFileAsync(provider1.LogFilePath));
        }

        Assert.Equal(["2024-01-02.log", "2024-01-02_001.log"], GetFileNames(tempDirectory));
        Assert.Equal(["previous run", "first provider 0", "first provider 1", "first provider 2", "SECOND 0", "SECOND 1", "SECOND 2"], await ReadAllLinesAsync(tempDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetentionPolicyKeepsTheFileThatAnotherProviderIsWriting(bool append)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxRetainedFiles = 1;
        options.Append = append;
        if (append)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("previous run");
        }

        await using (var provider1 = new FileLoggerProvider(options, timeProvider))
        await using (var provider2 = new FileLoggerProvider(options, timeProvider))
        {
            Assert.EndsWith("2024-01-02.log", provider1.LogFilePath);
            Assert.EndsWith("2024-01-02_001.log", provider2.LogFilePath);

            timeProvider.Advance(TimeSpan.FromDays(1));
            provider2.CreateLogger("Test").LogInformation("The next day");
            await provider2.FlushAsync(TestContext.Current.CancellationToken);

            // Only the file that nobody writes is deleted
            Assert.Equal(["2024-01-02.log", "2024-01-03.log"], GetFileNames(tempDirectory));
        }

        // The file is not in use anymore, so the next run deletes it
        await using (new FileLoggerProvider(options, timeProvider))
        {
        }

        Assert.HasCount(1, GetFileNames(tempDirectory));
    }

    [Theory]
    [InlineData("app-", ".log", 3, new[] { "app-worker-2024-01-01.log", "app-worker-2024-01-02.log.gz", "app-2024-01-01-12.log", "app-2024-13-01.log", "app-2024-01-01.log.csv" })]
    [InlineData("", ".log", 2, new[] { "0-nginx.log", "0-orders.log.csv", "2024-01-01_01.log", "2024-01-01_000.log", "2024-01-01_0001.log", "2024-01-01 .log" })]
    [InlineData("", "", 2, new[] { "0-nginx.log", "2024-01-01.log", "data.gz" })]
    public async Task RetentionPolicyIgnoresTheFilesOfTheOtherApplications(string prefix, string extension, int maxRetainedFiles, string[] otherFiles)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        foreach (var fileName in otherFiles)
        {
            tempDirectory.CreateEmptyFile(fileName);
        }

        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.FileNamePrefix = prefix;
        options.FileNameExtension = extension;
        options.MaxRetainedFiles = maxRetainedFiles;
        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            for (var i = 0; i < 5; i++)
            {
                provider.CreateLogger("Test").LogInformation("Day {Index}", i);
                timeProvider.Advance(TimeSpan.FromDays(1));
            }
        }

        var expectedFiles = Enumerable.Range(5 - maxRetainedFiles, maxRetainedFiles).Select(day => $"{prefix}{StartDate.AddDays(day):yyyy-MM-dd}{extension}");
        Assert.Equal(otherFiles.Concat(expectedFiles).Order(StringComparer.Ordinal), GetFileNames(tempDirectory));
    }

    [Theory]
    [InlineData(RollInterval.None)]
    [InlineData(RollInterval.Daily)]
    public async Task RetentionPolicyIsAppliedWhenTheProviderStarts(RollInterval rollInterval)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.RollInterval = rollInterval;
        options.MaxRetainedFiles = 2;
        for (var i = 0; i < 6; i++)
        {
            await using var provider = new FileLoggerProvider(options, timeProvider);
            provider.CreateLogger("Test").LogInformation("Run {Index}", i);
            timeProvider.Advance(TimeSpan.FromDays(1));
        }

        Assert.Equal(["Run 4", "Run 5"], await ReadAllLinesAsync(tempDirectory));
        Assert.HasCount(2, GetFileNames(tempDirectory));
    }

    [Fact]
    public async Task TheFileNamePrefixCanContainADirectory()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.FileNamePrefix = "sub/app-";
        options.MaxFileSizeInBytes = 1;
        options.MaxRetainedFiles = 2;
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            for (var i = 0; i < 4; i++)
            {
                provider.CreateLogger("Test").LogInformation("message");
            }
        }

        Assert.Equal(["app-2024-01-02_002.log", "app-2024-01-02_003.log"], new DirectoryInfo(Path.Combine(tempDirectory.FullPath, "sub")).GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AMessageOfThePreviousPeriodIsWrittenToTheCurrentFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxRetainedFiles = 2;
        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("day 1");

            // The time of the message is read before it is formatted, and the message is queued after
            logger.Log(LogLevel.Information, default, 0, exception: null, (_, _) =>
            {
                timeProvider.Advance(TimeSpan.FromDays(1));
                logger.LogInformation("day 2");
                return "day 1, late";
            });
            logger.LogInformation("day 2 again");
        }

        Assert.Equal(["2024-01-02.log", "2024-01-03.log"], GetFileNames(tempDirectory));
        Assert.Equal(["day 1", "day 2", "day 1, late", "day 2 again"], await ReadAllLinesAsync(tempDirectory));
    }

    [Theory]
    [InlineData(RollInterval.None)]
    [InlineData(RollInterval.Daily)]
    public async Task TheFilesStayInTheLastPeriodWhenTheClockGoesBack(RollInterval rollInterval)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new AdjustableTimeProvider { UtcNow = StartDate };
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.RollInterval = rollInterval;
        options.MaxFileSizeInBytes = 20;
        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("message 1");
            timeProvider.UtcNow = StartDate.AddDays(-2);
            for (var i = 2; i <= 5; i++)
            {
                logger.LogInformation("message {Index}", i);
            }

            timeProvider.UtcNow = StartDate.AddDays(1);
            logger.LogInformation("message 6");
        }

        // Ordering the files by name still orders the messages
        Assert.Equal(["message 1", "message 2", "message 3", "message 4", "message 5", "message 6"], await ReadAllLinesAsync(tempDirectory));
        Assert.All(GetFileNames(tempDirectory), fileName => Assert.DoesNotStartWith("2023", fileName));
    }

    [Fact]
    public async Task OneFilePerPeriodIsCreatedWhenSeveralThreadsLog()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        await using (var provider = new FileLoggerProvider(CreateMessageOnlyOptions(tempDirectory), timeProvider))
        {
            var logger = provider.CreateLogger("Test");
            using var stop = new CancellationTokenSource();
            var threads = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        logger.LogInformation("Message");
                    }
                }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            for (var i = 0; i < 20; i++)
            {
                await provider.FlushAsync(TestContext.Current.CancellationToken);
                timeProvider.Advance(TimeSpan.FromDays(1));
            }

            await stop.CancelAsync();
            await Task.WhenAll(threads);
        }

        Assert.All(GetFileNames(tempDirectory), fileName => Assert.DoesNotContain("_", fileName));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(25)]
    public async Task AppendWritesToTheLastFileOfThePeriod(int lastMessageLength)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Append = true;

        // The line breaks have 1 or 2 bytes, depending on the platform
        options.MaxFileSizeInBytes = 30;
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("first 0123456789");
            logger.LogInformation("second 0123456789");
            logger.LogInformation("3");
        }

        Assert.Equal(["2024-01-02.log", "2024-01-02_001.log"], GetFileNames(tempDirectory));

        // The last file has room for these messages, so the restarts do not create a file
        for (var i = 4; i <= 5; i++)
        {
            await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate));
            provider.CreateLogger("Test").LogInformation("{Index}", i);
        }

        Assert.Equal(["2024-01-02.log", "2024-01-02_001.log"], GetFileNames(tempDirectory));

        // It is full now
        var lastMessage = new string('x', lastMessageLength);
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            provider.CreateLogger("Test").LogInformation("{Message}", lastMessage);
        }

        Assert.Equal(["2024-01-02.log", "2024-01-02_001.log", "2024-01-02_002.log"], GetFileNames(tempDirectory));
        Assert.Equal(["first 0123456789", "second 0123456789", "3", "4", "5", lastMessage], await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    public async Task AppendUsesTheNextNameWhenTheFileIsReadOnly()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var filePath = tempDirectory.CreateTextFile("2024-01-02.log", "read-only\n").Value;
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Append = true;
        File.SetAttributes(filePath, FileAttributes.ReadOnly);
        try
        {
            await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate));
            provider.CreateLogger("Test").LogInformation("message");
        }
        finally
        {
            File.SetAttributes(filePath, FileAttributes.Normal);
        }

        Assert.Equal(["2024-01-02.log", "2024-01-02_001.log"], GetFileNames(tempDirectory));
        Assert.Equal(["read-only", "message"], await ReadAllLinesAsync(tempDirectory));
    }

    [Theory]
    [InlineData("complete\n", new[] { "complete", "message" })]
    [InlineData("complete\ncut", new[] { "complete", "cut", "message" })]
    [InlineData("", new[] { "message" })]
    public async Task AppendDoesNotContinueALineThatWasCut(string existingContent, string[] expectedLines)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        tempDirectory.CreateTextFile("2024-01-02.log", existingContent);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Append = true;
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            provider.CreateLogger("Test").LogInformation("message");
        }

        Assert.Equal(["2024-01-02.log"], GetFileNames(tempDirectory));
        Assert.Equal(expectedLines, await File.ReadAllLinesAsync(Path.Combine(tempDirectory.FullPath, "2024-01-02.log"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(LogFileCompression.GZip)]
    [InlineData(LogFileCompression.Brotli)]
#if NET11_0_OR_GREATER
    [InlineData(LogFileCompression.Zstandard)]
#endif
    public async Task TheMessagesOfACompressedFileCanBeReadAfterAFullDisk(LogFileCompression compression)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        var disk = new FakeDisk(isBuffered: false);
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = compression;
        options.MaxRetainedFiles = 2;
        await using (var provider = new FileLoggerProvider(options, timeProvider, disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            await LogAsync("before", count: 100);

            // The disk stays full longer than the interval between two attempts to create a file
            disk.IsFull = true;
            for (var i = 0; i < 5; i++)
            {
                await LogAsync("lost", count: 20);
                timeProvider.Advance(TimeSpan.FromMinutes(1));
            }

            Assert.HasCount(1, GetFileNames(tempDirectory));

            disk.IsFull = false;
            await LogAsync("after", count: 100);

            async Task LogAsync(string text, int count)
            {
                for (var i = 0; i < count; i++)
                {
                    logger.LogInformation("{Text} {Index}", text, i);
                    await provider.FlushAsync(TestContext.Current.CancellationToken);
                }
            }
        }

        var fileNames = GetFileNames(tempDirectory);
        Assert.HasCount(2, fileNames);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"before {i}"), await ReadCompleteLinesAsync(fileNames[0]));
        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"after {i}"), await ReadCompleteLinesAsync(fileNames[1]));
        Assert.HasCount(1, errors.GetLines(tempDirectory.FullPath));

        // The first file has no end, so the decompression can report an error once everything is read
        async Task<List<string>> ReadCompleteLinesAsync(string fileName)
        {
            await using var stream = OpenLogFile(Path.Combine(tempDirectory.FullPath, fileName));
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            try
            {
                while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { } line)
                {
                    lines.Add(line);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
            {
            }

            return lines;
        }
    }

    [Theory]
    [InlineData(LogFileCompression.None)]
    [InlineData(LogFileCompression.GZip)]
    public async Task WritingContinuesWhenClosingTheRolledFileFails(LogFileCompression compression)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = compression;

        // Only the first file fails
        var streamCount = 0;
        var disk = new FakeDisk(isBuffered: compression is LogFileCompression.None);
        await using (var provider = new FileLoggerProvider(options, timeProvider, stream => streamCount++ is 0 ? disk.CreateStream(stream) : stream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("day 1");
            await provider.FlushAsync(TestContext.Current.CancellationToken);

            disk.FailsToClose = true;
            timeProvider.Advance(TimeSpan.FromDays(1));
            logger.LogInformation("day 2");
            await provider.FlushAsync(TestContext.Current.CancellationToken);
            Assert.HasCount(1, errors.GetLines(tempDirectory.FullPath));

            timeProvider.Advance(TimeSpan.FromDays(1));
            logger.LogInformation("day 3");
        }

        Assert.Equal(["2024-01-02", "2024-01-03", "2024-01-04"], GetFileNames(tempDirectory).Select(name => name[..10]));
        foreach (var (fileName, day) in GetFileNames(tempDirectory).Skip(1).Zip(["day 2", "day 3"]))
        {
            await using var stream = OpenLogFile(Path.Combine(tempDirectory.FullPath, fileName));
            using var reader = new StreamReader(stream);
            Assert.Equal(day + Environment.NewLine, await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData(LogFileCompression.None, false)]
    [InlineData(LogFileCompression.None, true)]
    [InlineData(LogFileCompression.GZip, false)]
    [InlineData(LogFileCompression.GZip, true)]
    public async Task DisposeDoesNotThrowWhenTheDiskIsFull(LogFileCompression compression, bool disposeAsync)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        var disk = new FakeDisk(isBuffered: compression is LogFileCompression.None);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = compression;
        var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream);
        var logger = provider.CreateLogger("Test");
        logger.LogInformation("message");
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        disk.IsFull = true;
        logger.LogInformation("lost");
        if (disposeAsync)
        {
            await provider.DisposeAsync();
        }
        else
        {
            provider.Dispose();
        }

        Assert.HasCount(1, errors.GetLines(tempDirectory.FullPath));

        // The handle is released, otherwise the file could not be opened exclusively
        await using var stream = new FileStream(provider.LogFilePath!, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.NotEqual(0, stream.Length);
    }

    [Fact]
    public async Task AFullDiskIsReportedOnce()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        var disk = new FakeDisk(isBuffered: true);
        await using var provider = new FileLoggerProvider(CreateMessageOnlyOptions(tempDirectory), new FakeTimeProvider(StartDate), disk.CreateStream);
        for (var i = 1; i <= 2; i++)
        {
            disk.IsFull = true;
            await LogAsync(count: 100);
            Assert.HasCount(i, errors.GetLines(tempDirectory.FullPath));

            disk.IsFull = false;
            await LogAsync(count: 1);
            Assert.HasCount(i, errors.GetLines(tempDirectory.FullPath));
        }

        async Task LogAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                provider.CreateLogger("Test").LogInformation("message");
                await provider.FlushAsync(TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public async Task AFailedCompressionOnRollKeepsOnlyTheTextFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = LogFileCompression.GZip;
        options.CompressionMode = LogFileCompressionMode.OnRoll;

        // The disk has room for the start of the compressed file
        var disk = new FakeDisk(isBuffered: false) { FailsToClose = true };
        await using (var provider = new FileLoggerProvider(options, timeProvider, stream => ((FileStream)stream).Name.EndsWith(".gz", StringComparison.Ordinal) ? disk.CreateStream(stream) : stream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("day 1");
            timeProvider.Advance(TimeSpan.FromDays(1));
            logger.LogInformation("day 2");
        }

        Assert.Equal(["2024-01-02.log", "2024-01-03.log"], GetFileNames(tempDirectory));
        Assert.Equal(["day 1", "day 2"], await ReadAllLinesAsync(tempDirectory));
        Assert.Contains("Could not compress", Assert.Single(errors.GetLines(tempDirectory.FullPath)));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task TheRolledFileIsCompressedOnceTheNextFileCanBeCreated()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = LogFileCompression.GZip;
        options.CompressionMode = LogFileCompressionMode.OnRoll;
        options.MaxRetainedFiles = 2;
        await using var provider = new FileLoggerProvider(options, timeProvider);
        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 2; i++)
        {
            logger.LogInformation("day {Index}", i);
            await provider.FlushAsync(TestContext.Current.CancellationToken);
            timeProvider.Advance(TimeSpan.FromDays(1));
        }

        // A read-only directory makes the roll fail
        SetDirectoryWritable(tempDirectory.FullPath, writable: false);
        try
        {
            logger.LogInformation("lost");
            await provider.FlushAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            SetDirectoryWritable(tempDirectory.FullPath, writable: true);
        }

        Assert.Equal(["2024-01-02.log.gz", "2024-01-03.log"], GetFileNames(tempDirectory));

        timeProvider.Advance(TimeSpan.FromMinutes(1));
        logger.LogInformation("day 2");
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["2024-01-03.log.gz", "2024-01-04.log"], GetFileNames(tempDirectory));
    }

    [Theory]
    [InlineData(LogFileCompression.GZip)]
    [InlineData(LogFileCompression.Brotli)]
#if NET11_0_OR_GREATER
    [InlineData(LogFileCompression.Zstandard)]
#endif
    public async Task TheFilesCompressedUnderLoadReachTheSizeLimit(LogFileCompression compression)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = compression;
        options.MaxFileSizeInBytes = 20_000;
        options.FlushInterval = TimeSpan.FromHours(1);
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate)))
        {
            var logger = provider.CreateLogger("Test");
            for (var i = 0; i < 10_000; i++)
            {
                logger.LogInformation("Order {Id} processed for customer {Customer} in {Elapsed} ms", i, i * 7919 % 10_007, i * 31 % 997);
            }
        }

        var files = new DirectoryInfo(tempDirectory.FullPath).GetFiles().OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
        Assert.HasCountGreaterThan(2, files);
        Assert.HasCount(10_000, await ReadAllLinesAsync(tempDirectory));

        // The end of the compressed stream is not known when the last message is written
        Assert.All(files, file => Assert.True(file.Length <= 20_000 + 32, $"{file.Name} has {file.Length} bytes"));
        Assert.All(files[..^1], file => Assert.True(file.Length >= 19_000, $"{file.Name} only has {file.Length} bytes"));
    }

    [Fact]
    public async Task TheMessagesCompressedContinuouslyAreFlushedTogether()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var disk = new FakeDisk(isBuffered: false);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = LogFileCompression.GZip;
        options.FlushInterval = TimeSpan.FromHours(1);
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            for (var i = 0; i < 50; i++)
            {
                // Let the queue become empty
                logger.LogInformation("message {Index}", i);
                await Task.Delay(TimeSpan.FromMilliseconds(1), TestContext.Current.CancellationToken);
            }

            Assert.Equal(0, disk.FlushCount);

            // An explicit flush does not wait for the interval
            await provider.FlushAsync(TestContext.Current.CancellationToken);
            Assert.Equal(1, disk.FlushCount);
        }

        Assert.HasCount(50, await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    public async Task TheMessagesCompressedContinuouslyAreFlushedAfterTheInterval()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var disk = new FakeDisk(isBuffered: false);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Compression = LogFileCompression.GZip;
        options.FlushInterval = TimeSpan.FromMilliseconds(50);
        await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream);

        // No other message wakes up the writer
        provider.CreateLogger("Test").LogInformation("message");
        while (disk.FlushCount is 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(FileLoggerQueueFullMode.DropWrite, "simple", new[] { "first", "m1", "m2" })]
    [InlineData(FileLoggerQueueFullMode.DropOldest, "simple", new[] { "first", "m4", "m5" })]
    [InlineData(FileLoggerQueueFullMode.DropWrite, "json", new[] { "first", "m1", "m2" })]
    public async Task TheNumberOfDroppedMessagesIsWritten(FileLoggerQueueFullMode queueFullMode, string formatterName, string[] expectedMessages)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        using var disk = new BlockingDisk();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.FormatterName = formatterName;
        options.MaxQueueLength = 2;
        options.QueueFullMode = queueFullMode;
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("first");
            disk.WaitForWrite(TestContext.Current.CancellationToken);
            for (var i = 1; i <= 5; i++)
            {
                logger.LogInformation("m{Index}", i);
            }

            disk.Unblock();
            await provider.FlushAsync(TestContext.Current.CancellationToken);

            // The messages are counted once
            logger.LogInformation("last");
        }

        var lines = await ReadAllLinesAsync(tempDirectory);
        if (formatterName is FileFormatterNames.Json)
        {
            var entries = lines.Select(line => JsonElement.Parse(line)).ToArray();
            Assert.Equal(3, Assert.Single(entries, entry => entry.GetProperty("State").TryGetProperty("DroppedMessageCount", out _)).GetProperty("State").GetProperty("DroppedMessageCount").GetInt32());
            lines = [.. entries.Select(entry => entry.GetProperty("Message").GetString()!)];
        }

        Assert.Equal([.. expectedMessages, "3 message(s) dropped because the queue of the file logger was full", "last"], lines);
    }

    [Theory]
    [InlineData(false, "2024-01-02_003.log")]
    [InlineData(true, "2024-01-02_002.log")]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task TheMessagesAreWrittenToADirectoryThatCannotBeListed(bool append, string expectedFileName)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        tempDirectory.CreateTextFile("2024-01-02.log", "run 1\n");
        tempDirectory.CreateEmptyFile("2024-01-02_001.log.gz");
        tempDirectory.CreateTextFile("2024-01-02_002.log", "run 3\n");
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Append = append;
        SetUnixFileMode(tempDirectory.FullPath, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate));
            Assert.Equal(expectedFileName, Path.GetFileName(provider.LogFilePath));
            provider.CreateLogger("Test").LogInformation("run 4");
        }
        finally
        {
            SetDirectoryWritable(tempDirectory.FullPath, writable: true);
        }

        Assert.Equal(["run 1", "run 3", "run 4"], await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task RetentionPolicyDeletesTheFilesThatCannotBeRead()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxRetainedFiles = 2;
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        }

        await using (var provider = new FileLoggerProvider(options, timeProvider))
        {
            for (var i = 0; i < 4; i++)
            {
                provider.CreateLogger("Test").LogInformation("Day {Index}", i);
                timeProvider.Advance(TimeSpan.FromDays(1));
            }
        }

        Assert.Equal(["2024-01-04.log", "2024-01-05.log"], GetFileNames(tempDirectory));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task AppendKeepsWhatAnotherProviderWritesBeforeTheFileIsLocked()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var path = tempDirectory.CreateTextFile("2024-01-02.log", "first\n").Value;
        await using var current = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete);
        await using var next = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
        Assert.False(UnixFileLock.TryLockForAppend(next));

        // The provider that uses the file stops after the next one opened it
        current.Seek(0, SeekOrigin.End);
        current.Write("second\n"u8);
        await current.DisposeAsync();
        Assert.True(UnixFileLock.TryLockForAppend(next));
        next.Write("third\n"u8);
        await next.DisposeAsync();

        Assert.Equal(["first", "second", "third"], await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    public void AFlushRequestedWhileTheQueueStopsWaitsForTheLastFlush()
    {
        var queue = new LogMessageQueue(capacity: 10, FileLoggerQueueFullMode.Wait);
        queue.Add(new LogMessage("message", StartDate));
        queue.Complete();
        Assert.Equal(LogQueueItem.Message, queue.Take(Timeout.InfiniteTimeSpan, out _, out _));
        Assert.Equal(LogQueueItem.Completed, queue.Take(Timeout.InfiniteTimeSpan, out _, out _));

        // The reader flushes the file before it stops the queue
        var flush = queue.RequestFlush();
        Assert.False(flush.IsCompleted);

        queue.Stop();
        Assert.True(flush.IsCompleted);
        Assert.True(queue.RequestFlush().IsCompleted);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task TheNumberOfDroppedMessagesIsKeptWhenItCannotBeWritten()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        using var disk = new BlockingDisk();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxQueueLength = 1;
        options.QueueFullMode = FileLoggerQueueFullMode.DropWrite;

        // The file has room for the messages, but not for the number of dropped messages
        options.MaxFileSizeInBytes = 30;
        await using (var provider = new FileLoggerProvider(options, timeProvider, disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("first");
            disk.WaitForWrite(TestContext.Current.CancellationToken);
            for (var i = 1; i <= 3; i++)
            {
                logger.LogInformation("m{Index}", i);
            }

            // A read-only directory makes the roll fail
            SetDirectoryWritable(tempDirectory.FullPath, writable: false);
            try
            {
                disk.Unblock();
                await provider.FlushAsync(TestContext.Current.CancellationToken);
            }
            finally
            {
                SetDirectoryWritable(tempDirectory.FullPath, writable: true);
            }

            timeProvider.Advance(TimeSpan.FromMinutes(1));
            logger.LogInformation("last");
        }

        Assert.Equal(["first", "m1", "last", "2 message(s) dropped because the queue of the file logger was full"], await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    public async Task TheNumberOfDroppedMessagesDoesNotStartTheNextPeriod()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        using var disk = new BlockingDisk();
        var timeProvider = new FakeTimeProvider(StartDate);
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxQueueLength = 2;
        options.QueueFullMode = FileLoggerQueueFullMode.DropWrite;
        await using (var provider = new FileLoggerProvider(options, timeProvider, disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("first");
            disk.WaitForWrite(TestContext.Current.CancellationToken);

            // The file is flushed the next day, between two messages of the first day
            logger.LogInformation("m1");
            var flush = provider.FlushAsync(TestContext.Current.CancellationToken);
            logger.LogInformation("m2");
            logger.LogInformation("m3");
            timeProvider.Advance(TimeSpan.FromDays(1));
            disk.Unblock();
            await flush;
        }

        Assert.Equal(["2024-01-02.log"], GetFileNames(tempDirectory));
        Assert.Equal(["first", "m1", "1 message(s) dropped because the queue of the file logger was full", "m2"], await ReadAllLinesAsync(tempDirectory));
    }

    [Fact]
    public async Task AFormatterThatFailsOnTheDroppedMessagesDoesNotPreventTheFlush()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        using var disk = new BlockingDisk();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.Formatter = new IntegerStateFormatter();
        options.MaxQueueLength = 1;
        options.QueueFullMode = FileLoggerQueueFullMode.DropWrite;
        await using var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream);
        var logger = provider.CreateLogger("Test");
        logger.Log(LogLevel.Information, default, 0, exception: null, (_, _) => "");
        disk.WaitForWrite(TestContext.Current.CancellationToken);
        for (var i = 1; i <= 3; i++)
        {
            logger.Log(LogLevel.Information, default, i, exception: null, (_, _) => "");
        }

        disk.Unblock();
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal("0" + Environment.NewLine + "1" + Environment.NewLine, await ReadLogFileAsync(provider.LogFilePath));
    }

    [Fact]
    public async Task FlushAsyncDoesNotDropAMessage()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        using var disk = new BlockingDisk();
        var options = CreateMessageOnlyOptions(tempDirectory);
        options.MaxQueueLength = 3;
        options.QueueFullMode = FileLoggerQueueFullMode.DropOldest;
        await using (var provider = new FileLoggerProvider(options, new FakeTimeProvider(StartDate), disk.CreateStream))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogInformation("first");
            disk.WaitForWrite(TestContext.Current.CancellationToken);
            for (var i = 1; i <= 3; i++)
            {
                logger.LogInformation("m{Index}", i);
            }

            var flush = provider.FlushAsync(TestContext.Current.CancellationToken);
            Assert.False(flush.IsCompleted);
            disk.Unblock();
            await flush;
            Assert.Equal(["first", "m1", "m2", "m3"], (await ReadLogFileAsync(provider.LogFilePath)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
    }

    [Fact]
    public async Task TheMessagesAreNotFormattedWhenTheyCannotBeWritten()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var filePath = tempDirectory.CreateEmptyFile("file.txt");

        // The directory cannot be created because a file with the same name already exists
        await using var providerWithoutFile = new FileLoggerProvider(filePath.Value);
        AssertIsDisabled(providerWithoutFile);

        await using var provider = new FileLoggerProvider(tempDirectory.FullPath);
        Assert.True(provider.CreateLogger("Test").IsEnabled(LogLevel.Critical));
        await provider.DisposeAsync();
        AssertIsDisabled(provider);
        await provider.FlushAsync(TestContext.Current.CancellationToken);

        static void AssertIsDisabled(FileLoggerProvider provider)
        {
            var logger = provider.CreateLogger("Test");
            Assert.False(logger.IsEnabled(LogLevel.Critical));
            logger.Log(LogLevel.Critical, default, 0, exception: null, (_, _) => throw new InvalidOperationException("The message is formatted"));
        }
    }

    [Theory]
    [InlineData("x", "simple", "TimestampFormat")]
    [InlineData("yyyy", "jsno", "FormatterName")]
    public async Task InvalidFormatOptions(string timestampFormat, string formatterName, string expectedOption)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var errors = ConsoleErrorRecorder.Instance;
        FileLoggerOptions CreateOptions(string timestampFormat, string formatterName) => new() { Directory = tempDirectory.FullPath, TimestampFormat = timestampFormat, FormatterName = formatterName };

        var exception = Assert.Throws<InvalidOperationException>(() => new FileLoggerProvider(CreateOptions(timestampFormat, formatterName)));
        Assert.Contains(expectedOption, exception.Message);

        // The provider keeps the previous options when the configuration becomes invalid
        var monitor = new TestOptionsMonitor(CreateOptions("'valid'", FileFormatterNames.Simple));
        await using var provider = new FileLoggerProvider(monitor);
        monitor.Change(CreateOptions(timestampFormat, formatterName), name: null);
        provider.CreateLogger("Test").LogInformation("message");
        await provider.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal("[valid] [INFO] [Test] message", (await ReadLogFileAsync(provider.LogFilePath)).Trim());
        Assert.NotEmpty(errors.GetLines("The new options of the file logger are ignored: " + exception.Message));
    }

    [Fact]
    public async Task ACustomFormatterCanUseAnyTimestampFormat()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = tempDirectory.FullPath, TimestampFormat = "x", FormatterName = "csv", Formatter = new CsvFileFormatter() });
        Assert.NotNull(provider.LogFilePath);
    }

    [Fact]
    public async Task TheChangesOfTheOtherNamedOptionsAreIgnored()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        var monitor = new TestOptionsMonitor(new FileLoggerOptions { Directory = tempDirectory.FullPath, TimestampFormat = null });
        await using var provider = new FileLoggerProvider(monitor);
        var logger = provider.CreateLogger("Test");

        monitor.Change(new FileLoggerOptions { MinLevel = LogLevel.Critical }, "audit");
        Assert.True(logger.IsEnabled(LogLevel.Information));

        monitor.Change(new FileLoggerOptions { MinLevel = LogLevel.Critical }, Microsoft.Extensions.Options.Options.DefaultName);
        Assert.False(logger.IsEnabled(LogLevel.Information));
    }

    [Theory]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    public async Task JsonFormatterWritesTheNumbersThatAreNotFinite(double value, string expected)
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            FormatterName = FileFormatterNames.Json,
            IncludeScopes = true,
        });

        var logger = provider.CreateLogger("Test");
        using (logger.BeginScope("Scope {Double} {Float}", value, (float)value))
        {
            logger.LogInformation("Ratio {Double} {Float} {Finite}", value, (float)value, 1.5);
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var root = JsonElement.Parse(await ReadLogFileAsync(provider.LogFilePath));
        foreach (var element in new[] { root.GetProperty("State"), root.GetProperty("Scopes")[0] })
        {
            Assert.Equal(expected, element.GetProperty("Double").GetString());
            Assert.Equal(expected, element.GetProperty("Float").GetString());
        }

        Assert.Equal(1.5, root.GetProperty("State").GetProperty("Finite").GetDouble());
    }

    [Theory]
    [InlineData("category")]
    [InlineData("event")]
    [InlineData("scope")]
    [InlineData("message")]
    [InlineData("exception")]
    public async Task EscapeControlCharactersEscapesEverySegment(string segment)
    {
        const string Text = "a\\b\r\n\t\0\u001F\u007F\u0085\u009F\u2027\u2028\u2029\u202A\u202E\u202F\u2065\u2066\u2069\u206Aé\u200F";
        const string EscapedText = @"a\\b\r\n\t\u0000\u001f\u007f\u0085\u009f" + "\u2027" + @"\u2028\u2029\u202a\u202e" + "\u202F\u2065" + @"\u2066\u2069" + "\u206Aé\u200F";
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(new FileLoggerOptions
        {
            Directory = tempDirectory.FullPath,
            EscapeControlCharacters = true,
            IncludeEventId = true,
            IncludeScopes = true,
        });

        string GetText(string name) => name == segment ? Text : name;
        var logger = provider.CreateLogger(GetText("category"));
        using (logger.BeginScope(GetText("scope")))
        {
            logger.Log(LogLevel.Information, new EventId(1, GetText("event")), 0, segment is "exception" ? new InvalidOperationException(Text) : null, (_, _) => GetText("message"));
        }

        await provider.FlushAsync(TestContext.Current.CancellationToken);
        var content = await ReadLogFileAsync(provider.LogFilePath);
        Assert.Contains(EscapedText, content);
        Assert.EndsWith(Environment.NewLine, content);
        Assert.DoesNotContain(content[..^Environment.NewLine.Length], char.IsControl);
    }

    [Fact]
    public async Task ReadmeExample_ReadTheCurrentFile()
    {
        using var tempDirectory = TemporaryDirectory.Create();
        await using var provider = new FileLoggerProvider(tempDirectory.FullPath);
        var logger = provider.CreateLogger("Sample");

        #region FileLogger_ReadCurrentFile
        logger.LogInformation("Order created");
        await provider.FlushAsync();

        // The provider still writes to the file, so allow it to write, to roll and to delete the file.
        // On Windows, File.ReadAllText throws because it does not allow the other writers.
        await using var stream = new FileStream(provider.LogFilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        Assert.Contains("Order created", content);
        #endregion
    }

    private static FileLoggerOptions CreateMessageOnlyOptions(TemporaryDirectory directory)
    {
        return new FileLoggerOptions
        {
            Directory = directory.FullPath,
            RollInterval = RollInterval.Daily,
            IncludeProcessIdInFileName = false,
            TimestampFormat = null,
            IncludeCategory = false,
            IncludeLogLevel = false,
        };
    }

    /// <summary>Reads the lines of the log files, ordered by name.</summary>
    private static async Task<string[]> ReadAllLinesAsync(TemporaryDirectory directory)
    {
        var lines = new List<string>();
        foreach (var fileName in GetFileNames(directory))
        {
            await using var stream = OpenLogFile(Path.Combine(directory.FullPath, fileName));
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { } line)
            {
                lines.Add(line);
            }
        }

        return [.. lines];
    }

    private static Stream OpenLogFile(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Path.GetExtension(path) switch
        {
            ".gz" => new GZipStream(stream, CompressionMode.Decompress),
            ".br" => new BrotliStream(stream, CompressionMode.Decompress),
#if NET11_0_OR_GREATER
            ".zst" => new ZstandardStream(stream, CompressionMode.Decompress),
#endif
            _ => stream,
        };
    }

    /// <summary>Records the standard error stream, where the provider writes its warnings. The tests run in parallel, so they share the writer.</summary>
    private sealed class ConsoleErrorRecorder : TextWriter
    {
        private static readonly Lazy<ConsoleErrorRecorder> LazyInstance = new(() =>
        {
            var recorder = new ConsoleErrorRecorder(Console.Error);
            Console.SetError(recorder);
            return recorder;
        });

        private readonly ConcurrentQueue<string> _lines = new();

#pragma warning disable CA2213 // The recorder does not own the standard error stream
        private readonly TextWriter _writer;
#pragma warning restore CA2213

        private ConsoleErrorRecorder(TextWriter writer)
            : base(CultureInfo.InvariantCulture)
        {
            _writer = writer;
        }

        public static ConsoleErrorRecorder Instance => LazyInstance.Value;

        public override Encoding Encoding => _writer.Encoding;

        public string[] GetLines(string text) => [.. _lines.Where(line => line.Contains(text, StringComparison.Ordinal))];

        public override void Write(char value) => _writer.Write(value);

        public override void Write(char[] buffer, int index, int count) => _writer.Write(buffer, index, count);

        public override void WriteLine(string? value)
        {
            _lines.Enqueue(value ?? "");
            _writer.WriteLine(value);
        }
    }

    /// <summary>A disk that can be full. A buffered stream keeps the data it cannot write, as a <see cref="FileStream"/> does.</summary>
    private sealed class FakeDisk(bool isBuffered)
    {
        private volatile bool _isFull;
        private volatile bool _failsToClose;
        private int _flushCount;

        public bool IsFull
        {
            get => _isFull;
            set => _isFull = value;
        }

        /// <summary>Gets or sets a value indicating whether the data written after the last flush, such as the end of a compressed stream, cannot be written.</summary>
        public bool FailsToClose
        {
            get => _failsToClose;
            set => _failsToClose = value;
        }

        public int FlushCount => Volatile.Read(ref _flushCount);

        public Stream CreateStream(Stream stream) => new FakeDiskStream(this, stream);

        private sealed class FakeDiskStream(FakeDisk disk, Stream stream) : WriteOnlyStream
        {
            private readonly bool _isBuffered = disk.IsBuffered;
            private readonly MemoryStream _buffer = new();

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                if (_isBuffered)
                {
                    _buffer.Write(buffer);
                    return;
                }

                WriteToDisk(buffer);
            }

            public override void Flush()
            {
                Interlocked.Increment(ref disk._flushCount);
                if (_buffer.Length > 0)
                {
                    WriteToDisk(_buffer.GetBuffer().AsSpan(0, (int)_buffer.Length));
                    _buffer.SetLength(0);
                }

                stream.Flush();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try
                    {
                        if (_buffer.Length > 0)
                        {
                            WriteToDisk(_buffer.GetBuffer().AsSpan(0, (int)_buffer.Length));
                        }

                        if (_isBuffered && disk.FailsToClose)
                            throw new IOException("Cannot close the file");
                    }
                    finally
                    {
                        stream.Dispose();
                    }
                }

                base.Dispose(disposing);
            }

            private void WriteToDisk(ReadOnlySpan<byte> buffer)
            {
                if (disk.IsFull)
                    throw new IOException("No space left on device");

                if (disk.FailsToClose && !_isBuffered)
                {
                    // The start of the data is written
                    stream.Write(buffer[..(buffer.Length / 2)]);
                    throw new IOException("No space left on device");
                }

                stream.Write(buffer);
            }
        }

        private bool IsBuffered => isBuffered;
    }

    /// <summary>A disk whose first write waits for <see cref="Unblock"/>, so a test can fill the queue.</summary>
    private sealed class BlockingDisk : IDisposable
    {
        private readonly ManualResetEventSlim _writing = new();
        private readonly ManualResetEventSlim _unblocked = new();

        public Stream CreateStream(Stream stream) => new BlockingStream(this, stream);

        public void WaitForWrite(CancellationToken cancellationToken) => _writing.Wait(cancellationToken);

        public void Unblock() => _unblocked.Set();

        public void Dispose()
        {
            _writing.Dispose();
            _unblocked.Dispose();
        }

        private sealed class BlockingStream(BlockingDisk disk, Stream stream) : WriteOnlyStream
        {
            public override void Write(ReadOnlySpan<byte> buffer)
            {
                disk._writing.Set();
                disk._unblocked.Wait();
                stream.Write(buffer);
            }

            public override void Flush() => stream.Flush();
        }
    }

    private abstract class WriteOnlyStream : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public abstract override void Write(ReadOnlySpan<byte> buffer);

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class IntegerStateFormatter() : FileFormatter("integer")
    {
        public override void Write<TState>(in LogEntry<TState> logEntry, DateTimeOffset timestamp, FileLoggerOptions options, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
        {
            textWriter.Write((int)(object)logEntry.State!);
        }
    }

    private sealed class TestOptionsMonitor(FileLoggerOptions currentValue) : IOptionsMonitor<FileLoggerOptions>
    {
        private Action<FileLoggerOptions, string?>? _listener;

        public FileLoggerOptions CurrentValue => currentValue;

        public FileLoggerOptions Get(string? name) => currentValue;

        public IDisposable? OnChange(Action<FileLoggerOptions, string?> listener)
        {
            _listener += listener;
            return null;
        }

        public void Change(FileLoggerOptions options, string? name) => _listener?.Invoke(options, name);
    }

    /// <summary>A time provider whose clock can go back.</summary>
    private sealed class AdjustableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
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
