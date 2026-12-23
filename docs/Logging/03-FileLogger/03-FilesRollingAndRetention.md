---
title: Files, rolling and retention
description: Name the log files, start a new file every hour, day or month or at a size limit, keep the last files, and append to an existing file.
---

<!-- ref:../../../tests/Meziantou.Extensions.Logging.FileLogger.Tests/FileLoggerProviderTests.cs;region=FileLogger_RollingAndRetention;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## File names

A log file is named `{FileNamePrefix}{timestamp}-{processId}{FileNameExtension}`, for instance `2024-01-02-1234.log`:

| Option | Default | Description |
| --- | --- | --- |
| [FileNamePrefix](cref:Meziantou.Extensions.Logging.FileLoggerOptions.FileNamePrefix) | `""` | Text at the start of the name |
| [FileNameExtension](cref:Meziantou.Extensions.Logging.FileLoggerOptions.FileNameExtension) | `.log` | Extension of the name, including the dot |
| [IncludeProcessIdInFileName](cref:Meziantou.Extensions.Logging.FileLoggerOptions.IncludeProcessIdInFileName) | `true` | Add `-{processId}` after the timestamp |

The timestamp is the time at which the file is created, in UTC, with the precision of [RollInterval](cref:Meziantou.Extensions.Logging.RollInterval): `yyyy-MM-dd-HH` for [Hourly](cref:Meziantou.Extensions.Logging.RollInterval.Hourly), `yyyy-MM-dd` for [Daily](cref:Meziantou.Extensions.Logging.RollInterval.Daily), `yyyy-MM` for [Monthly](cref:Meziantou.Extensions.Logging.RollInterval.Monthly), and `yyyy-MM-dd-HH-mm-ss` for [None](cref:Meziantou.Extensions.Logging.RollInterval.None). As the timestamp comes first, ordering the files by name orders them chronologically.

When the name is already used, for instance by another process or because the file was rolled on its size, a suffix is added before the extension: `_001`, `_002`, and so on. A new file always gets the number that follows the highest one of its period, compressed files included, even when a lower number is free because its file was deleted. Without [Append](cref:Meziantou.Extensions.Logging.FileLoggerOptions.Append), every file is new, so two providers never write to the same file. A compressed file also gets the extension of its algorithm: see [Compression](04-Compression.md).

After `_999`, the numbers have more digits (`_1000`). The retention policy still orders these files correctly, but a tool that orders them by name does not. Choose [MaxFileSizeInBytes](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxFileSizeInBytes) and [RollInterval](cref:Meziantou.Extensions.Logging.RollInterval) so that a period needs fewer than 1,000 files.

## Start a new file

| Option | Default | A new file is created |
| --- | --- | --- |
| [RollInterval](cref:Meziantou.Extensions.Logging.RollInterval) | [None](cref:Meziantou.Extensions.Logging.RollInterval.None) | When the hour, the day or the month changes ([Hourly](cref:Meziantou.Extensions.Logging.RollInterval.Hourly), [Daily](cref:Meziantou.Extensions.Logging.RollInterval.Daily), [Monthly](cref:Meziantou.Extensions.Logging.RollInterval.Monthly)) |
| [MaxFileSizeInBytes](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxFileSizeInBytes) | `null` (no limit) | When the next message would make the file bigger than the limit |

- The periods are in UTC. A message goes to the file of the period in which it was logged, even when the background thread writes it after the period ended.
- The files never go back to a previous period. A message that a thread queues just after the first message of the next period goes to the file of the new period, and when the clock of the machine goes back, the messages stay in the current file until the clock catches up.
- The size limit is checked before each message, so the files stay under the limit. A single message bigger than the limit is still written, alone in its file.
- Both options can be combined: a new file every day, and another one when the file of the day is full.

## Keep the last files

[MaxRetainedFiles](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxRetainedFiles) deletes the oldest files when the provider starts and each time a new file is created, so that at most that many files remain. The default is `null`: no file is deleted.

The retention policy only considers the files whose name is one that the provider creates with its options: the prefix, a timestamp with the precision of the roll interval, the identifier of the process, the number and the extension, with or without the extension of a compression algorithm. The other files of the directory are neither counted nor deleted, such as `app-worker-2024-01-02.log` when the prefix is `app-`, or the files created with another roll interval. When [IncludeProcessIdInFileName](cref:Meziantou.Extensions.Logging.FileLoggerOptions.IncludeProcessIdInFileName) is `true` (the default), it also only considers the files that have the identifier of the current process in their name. That keeps it from deleting the files that another process writes in the same directory, but also means **the files of the previous runs of the application are never deleted**. Set [IncludeProcessIdInFileName](cref:Meziantou.Extensions.Logging.FileLoggerOptions.IncludeProcessIdInFileName) to `false`, as in the example above, to limit the number of files across restarts.

A file that a provider is writing is never deleted, whether the provider is in the same process or in another one, and a file that cannot be deleted is left in place. More files than the limit can then remain until the next file is created. On Linux and macOS, a file that a .NET application is reading is kept too.

These checks rely on the file locks of the operating system. Some network file systems do not support them: give each process its own directory or its own [FileNamePrefix](cref:Meziantou.Extensions.Logging.FileLoggerOptions.FileNamePrefix) there.

## Use other tools on the files

The provider keeps the current file open. When another tool deletes, moves or truncates it, such as `logrotate` or a cleanup script, the provider does not notice:

- After a move, the messages continue to go to the moved file until the next roll.
- After a deletion, the messages are lost until the next roll, without a warning. With the default options, there is no next roll.
- After a truncation (`copytruncate` in `logrotate`), the next messages are written at the previous position, after a block of null characters.

Prefer [RollInterval](cref:Meziantou.Extensions.Logging.RollInterval), [MaxFileSizeInBytes](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxFileSizeInBytes), [MaxRetainedFiles](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxRetainedFiles) and [compression](04-Compression.md) to these tools. When you need one, for instance to archive the files, set a roll interval and exclude the most recent file.

## Append to an existing file

By default, the provider creates a new file every time it starts. [Append](cref:Meziantou.Extensions.Logging.FileLoggerOptions.Append) reuses an existing file instead:

<!-- ref:../../../tests/Meziantou.Extensions.Logging.FileLogger.Tests/FileLoggerProviderTests.cs;region=FileLogger_Append;format=md-fenced-code-block;dedent=true -->
```csharp
options.Append = true;
options.RollInterval = RollInterval.Daily;
options.IncludeProcessIdInFileName = false; // Required to reuse the file after a restart
```
<!-- endref -->

The provider continues the last file of the current period. Its name must be one that the provider computes when it starts, so the name must be stable:

- [RollInterval](cref:Meziantou.Extensions.Logging.RollInterval) must be set: with [RollInterval.None](cref:Meziantou.Extensions.Logging.RollInterval.None), the name contains the seconds, so it changes on every start.
- [IncludeProcessIdInFileName](cref:Meziantou.Extensions.Logging.FileLoggerOptions.IncludeProcessIdInFileName) must be `false`, as the identifier of the process changes on every start.

With the default values of these two options, a new file is created on every start even when [Append](cref:Meziantou.Extensions.Logging.FileLoggerOptions.Append) is `true`. A file that another provider is writing, that is read-only, that is compressed, or that already reached [MaxFileSizeInBytes](cref:Meziantou.Extensions.Logging.FileLoggerOptions.MaxFileSizeInBytes), is not reused either: a new file is created with the next number. On Linux and macOS, a file that a .NET application is reading is not reused.

When the last line of the file has no line break, for instance after a crash, a line break is added before the first message. [Append](cref:Meziantou.Extensions.Logging.FileLoggerOptions.Append) is ignored when the files are compressed as they are written.
