---
title: Cancellation and killing
description: Cancel a running process with a cancellation token, kill it explicitly, or send it a signal.
---

## Cancel with a token

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_Cancellation;format=md-fenced-code-block;dedent=true -->
```csharp
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await ProcessWrapper.Create("long-running-process")
    .ExecuteAsync(cts.Token);  // throws OperationCanceledException if cancelled
```
<!-- endref -->

When the token is canceled, the process and all its descendants are killed, and awaiting the instance throws an `OperationCanceledException`. The validation does not run for a canceled process, and the exceptions of the input source and of the output targets are not thrown: the kill can make them fail. When the token is already canceled, [ExecuteAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteAsync) throws without starting the process.

Whether an execution is canceled is decided when the process completes. A token canceled after that, even before you await the instance, does not change the result: awaiting returns the exit code and the output of the process.

Once the token is canceled, the instance no longer waits for the end of the redirected streams. A process can start a background child that inherits its standard output, such as `sh -c "sleep 60 & echo started"`: once the process exits, the child no longer belongs to its process tree, so it is not killed. The instance still completes as soon as the process exits, even though the child keeps the stream open, and the output written after that point does not reach the targets: the stream is closed, so the child gets a broken pipe error when it writes.

In the same way, the input source is no longer read once the canceled process has exited. When the source is a [ProcessPipe](cref:Meziantou.Framework.ProcessPipe), the pipe is broken, so the process that writes to it does not wait forever. The standard input is never closed before the process is killed: the process cannot mistake a canceled input for a complete one. This also holds for the commands of a pipeline, and for processes connected by a [ProcessPipe](cref:Meziantou.Framework.ProcessPipe) that share the token: the first command can be killed before the next one, but the next one does not get the end of its input.

## Kill a process

[ExecuteAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteAsync) returns as soon as the process is started, so you can kill it while it runs:

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_Kill;format=md-fenced-code-block;dedent=true -->
```csharp
var process = ProcessWrapper.Create("long-running-process")
    .WithValidation(ProcessValidationMode.None)
    .ExecuteAsync();

process.Kill(); // or process.Kill(entireProcessTree: false)
await process;
```
<!-- endref -->

- [Kill()](cref:Meziantou.Framework.ProcessInstance.Kill) kills the process and its descendants. `Kill(entireProcessTree: false)` kills only the process.
- Killing a process that already exited does nothing.
- A killed process usually exits with a non-zero exit code: disable the validation, as in the example, or catch the [ProcessExecutionException](cref:Meziantou.Framework.ProcessExecutionException).

## Send a signal

On .NET 11, `ProcessInstance.Signal(PosixSignal)` sends a signal to the process, such as `SIGTERM` to ask it to stop gracefully. It returns the result of the operating system call, and throws an `InvalidOperationException` once the process has exited, even when a background child keeps its streams open: the id of an exited process can be given to another process.

## The process handle

[ProcessInstance.ProcessId](cref:Meziantou.Framework.ProcessInstance.ProcessId) and [StartDate](cref:Meziantou.Framework.ProcessInstance.StartDate) identify the running process. [UnsafeGetProcessHandle](cref:Meziantou.Framework.ProcessInstance.UnsafeGetProcessHandle) returns its `SafeProcessHandle`, for native APIs, or `null` once the process has exited: the handle is released as soon as the process exits, even if you never await the instance.

When something fails after the process has started, such as an interceptor that disabled a redirection the command needs, or an activity listener that throws, [ExecuteAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteAsync) kills the process before it throws: no process is left running without an instance to reach it. A redirection disabled by an interceptor is detected before the process starts.
