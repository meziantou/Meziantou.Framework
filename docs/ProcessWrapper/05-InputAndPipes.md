---
title: Input and pipes
description: Write text, bytes, a file or a stream to the standard input of a process, and connect processes together.
---

## Write to the standard input

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_InputStream;format=md-fenced-code-block;dedent=true -->
```csharp
// Pipe a string to stdin
var result = await ProcessWrapper.Create("cat")
    .WithInputStream(InputSource.FromText("Hello, World!"))
    .ExecuteBufferedAsync();

Console.WriteLine(result.Output.ToString());

// Pipe a file to stdin
var fileResult = await ProcessWrapper.Create("cat")
    .WithInputStream(InputSource.FromFile("input.txt"))
    .ExecuteBufferedAsync();

Console.WriteLine(fileResult.Output.ToString());

// Pipe from a TextReader
using var reader = new StringReader("Hello from reader");
var readerResult = await ProcessWrapper.Create("cat")
    .WithInputStream(InputSource.FromTextReader(reader))
    .ExecuteBufferedAsync();

Console.WriteLine(readerResult.Output.ToString());

// Pipe one process output to another process input
var pipe = new ProcessPipe(maxBufferSize: 256 * 1024);

var downstream = ProcessWrapper.Create("process-b")
    .WithInputStream(pipe)
    .ExecuteAsync();

await ProcessWrapper.Create("process-a")
    .WithArguments("--generate-data")
    .AddOutputStream(pipe)
    .ExecuteAsync();

await downstream;
```
<!-- endref -->

[WithInputStream](cref:Meziantou.Framework.ProcessWrapper.WithInputStream) takes an [InputSource](cref:Meziantou.Framework.InputSource):

| Source | Created with |
| --- | --- |
| A string, encoded in UTF-8 | [InputSource.FromText](cref:Meziantou.Framework.InputSource.FromText), or the string |
| Bytes | [InputSource.FromBytes](cref:Meziantou.Framework.InputSource.FromBytes), or a `byte[]` or `ReadOnlyMemory<byte>` |
| A file | [InputSource.FromFile](cref:Meziantou.Framework.InputSource.FromFile) |
| A `Stream` | [InputSource.FromStream](cref:Meziantou.Framework.InputSource.FromStream), or the stream |
| A `TextReader`, encoded in UTF-8 | [InputSource.FromTextReader](cref:Meziantou.Framework.InputSource.FromTextReader), or the reader |
| The output of another process | [InputSource.FromProcessPipe](cref:Meziantou.Framework.InputSource.FromProcessPipe), or a [ProcessPipe](cref:Meziantou.Framework.ProcessPipe) |

The source is read while the process runs, in chunks, and each chunk is sent to the process as soon as it is read, so a source can be larger than the memory, or produce its data over time. Do not dispose a `Stream` or a `TextReader` before the process completes. Streams, text readers, files and pipes are read asynchronously: waiting for their data does not block a thread, unless the stream or the reader itself only reads synchronously.

To consume a source yourself, call [ReadAsync](cref:Meziantou.Framework.InputSource.ReadAsync): it reads streams, text readers, files and pipes without blocking a thread, where [Read](cref:Meziantou.Framework.InputSource.Read) blocks until data is available.

The standard input is closed once the whole source is written, so a process that reads until the end of its input exits. Without [WithInputStream](cref:Meziantou.Framework.ProcessWrapper.WithInputStream), the standard input is not redirected.

The source is no longer read once the process exits, as the process reads no more input: awaiting the instance completes even when the source waits for data that never comes, such as `Console.In` or a [ProcessPipe](cref:Meziantou.Framework.ProcessPipe) nobody writes to. A background child of the process that inherited its standard input gets no input after that point. A [FakeProcess](cref:Meziantou.Framework.FakeProcess) is the exception: it keeps its standard input after it completes, so the whole source is written, and a test can read it.

## When the source fails

When reading the source throws, for example a network stream that is reset, the standard input is closed, so the process sees the end of its input, and awaiting the instance throws the exception of the source. This is what a shell does when a command of a pipeline fails: the next command gets the end of its input, and `set -o pipefail` reports the failure afterward. A process that commits what it read once its input ends, such as an import, cannot tell this truncated input from a complete one. When that matters, load the input before starting the process and pass it with [InputSource.FromBytes](cref:Meziantou.Framework.InputSource.FromBytes) or [InputSource.FromText](cref:Meziantou.Framework.InputSource.FromText), which cannot fail while the process runs, or make the input self-checking, with a count or a checksum the process verifies. A file is not enough: [InputSource.FromFile](cref:Meziantou.Framework.InputSource.FromFile) opens the file once the process has started.

## Reuse a source

A [ProcessWrapper](cref:Meziantou.Framework.ProcessWrapper) keeps its source, so each execution of the wrapper uses it, and so does each execution of a pipeline that contains the wrapper. Whether every execution gets the whole input depends on the source:

- A string, bytes and a file can be read again. Each execution reads the whole input from the start, including executions that run at the same time. A file is opened by each execution, so it sends the content of the file at that time.
- A `Stream`, a `TextReader` and a [ProcessPipe](cref:Meziantou.Framework.ProcessPipe) can be read only once. The first execution consumes them, and the next executions get what remains, usually nothing. Before each execution, call [WithInputStream](cref:Meziantou.Framework.ProcessWrapper.WithInputStream) with a new source.
- Executions that run at the same time cannot share a `Stream` or a `TextReader`, even through sources created separately from it: while an execution reads it, starting another one throws an `InvalidOperationException`, before the process is started. `Stream.Null` and `TextReader.Null` are the exception: they have no content, so executions can share them.

## Connect two processes

A [ProcessPipe](cref:Meziantou.Framework.ProcessPipe) connects the output of one process to the input of another one, as in the last example above. Add the pipe as an output target of the first process, and as the input source of the second one. Start the reading process first, or at the same time: the pipe buffers the data written in advance, up to `maxBufferSize` bytes (64 KB by default), then waits for the reader to consume it.

A pipe can be the target of several streams of one execution, such as both standard output and standard error, the equivalent of `2>&1 |` in a shell: the reading process gets the end of its input once all of them end. A pipe serves one execution: once its writer ended, awaiting an execution that writes to it again throws an `ObjectDisposedException`.

When the writing process cannot start, for example because its executable does not exist, the pipe ends, as in a shell: the reading process gets the end of its input, and completes. In the same way, when the reading process cannot start, the pipe is broken.

When the reading process exits, or stops reading its standard input, the pipe is broken: the standard output of the writing process is closed, as in a shell pipeline. The next write of the writing process fails with a broken pipe error (`EPIPE`, or `SIGPIPE` when the process does not ignore it), so a command that writes forever, such as `yes`, stops instead of running indefinitely. Most commands then exit with a non-zero exit code.

## The pipe operator

For a chain of commands, the `|` operator does the wiring:

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_PipeOperator;format=md-fenced-code-block;dedent=true -->
```csharp
var result = await (ProcessWrapper.Create("process-a")
    .WithArguments("--generate-data")
    | ProcessWrapper.Create("process-b")
    | ProcessWrapper.Create("process-c"))
    .ExecuteBufferedAsync();

// Buffered output corresponds to the last command (process-c)
foreach (var line in result.Output.StandardOutput)
{
    Console.WriteLine(line.Text);
}
```
<!-- endref -->

- The standard output of each command goes to the standard input of the next one.
- [ExecuteAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteAsync) and [ExecuteBufferedAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteBufferedAsync) on the pipeline start every command and return the result of the last one. With [ExecuteBufferedAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteBufferedAsync), the output is the output of the last command.
- The validation of every command applies: the pipeline fails when any command fails. See [Exit codes and errors](06-ExitCodesAndErrors.md).
- A command whose output is no longer read, because a later command exited first, usually exits with a non-zero exit code, so the pipeline fails. Disable the validation of the commands that can be cut short, as in `yes | head -n 1`:

<!-- ref:../../tests/Meziantou.Framework.ProcessWrapper.Tests/ProcessWrapperTests.cs;region=ProcessWrapper_PipeOperatorBrokenPipe;format=md-fenced-code-block;dedent=true -->
```csharp
// yes never ends by itself: it stops when head exits and closes the pipe.
// It then exits with a non-zero exit code, so its validation is disabled.
var result = await (ProcessWrapper.Create("yes").WithValidation(ProcessValidationMode.None)
    | ProcessWrapper.Create("head").WithArguments("-n", "1"))
    .ExecuteBufferedAsync();

Assert.Equal("y", result.Output.StandardOutput.Single().Text);
```
<!-- endref -->
