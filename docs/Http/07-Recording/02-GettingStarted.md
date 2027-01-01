---
title: Getting started
description: Install the package, record the responses of a service on the first run and replay them on the next ones.
---

## Install the package

<InstallNuGetPackage Id="Meziantou.Framework.Http.Recording" />

The examples omit the `using` directives: they need `using Meziantou.Framework.Http.Recording;`.

## Record, then replay

Put [HttpRecordingHandler](cref:Meziantou.Framework.Http.Recording.HttpRecordingHandler) between the `HttpClient` and the handler that sends the requests. It needs a store, the place where the recordings are saved, and options:

<!-- ref:../../../tests/Meziantou.Framework.Http.Recording.Tests/HttpRecordingHandlerTests.cs;region=HttpRecording_RecordThenReplay;format=md-fenced-code-block;dedent=true -->
```csharp
var store = new JsonHttpRecordingStore(recordingPath);
var options = new HttpRecordingOptions { AutoSave = true }; // Mode is Auto by default

using var innerHandler = new SocketsHttpHandler();
await using var recordingHandler = new HttpRecordingHandler(innerHandler, store, options);
using var httpClient = new HttpClient(recordingHandler);

// The first run calls the server and records the response. Later runs replay it.
var text = await httpClient.GetStringAsync(new Uri(serverUrl, "/api/text"));
Assert.Equal("hello integration", text);
```
<!-- endref -->

`serverUrl` is the address of the service the test calls. The same code behaves differently from one run to the next:

1. On the first run, the file at `recordingPath` does not exist. The request is sent to the service, and the handler records the request and its response.
2. When the handler is disposed, [AutoSave](cref:Meziantou.Framework.Http.Recording.HttpRecordingOptions.AutoSave) writes the recordings to the file.
3. On the next runs, the handler loads the file, finds the recorded request, and returns the recorded response. The service is not called, and the test passes even when it is down.

The default mode, [Auto](cref:Meziantou.Framework.Http.Recording.HttpRecordingMode.Auto), is what makes this work: it replays what was recorded and records what was not. Commit the recording file with your tests, and delete it to record again. [Recording modes](03-RecordingModes.md) describes the other modes.

## Save the recordings

Nothing is written until the recordings are saved. Either:

- set `AutoSave = true` and dispose the handler with `await using`, as above. A synchronous `Dispose` cannot save, and the save still happens when the `HttpClient` disposed the handler first;
- or call `recordingHandler.SaveAsync()` yourself, for instance at the end of a test or of a test session. It waits for the requests that are still being recorded, so they are part of the file.

A session that recorded no response does not write the store: a test run that only replayed, or whose requests all failed, leaves the recording file as it is. When saving fails, `DisposeAsync` throws, and calling it again tries again.

## What a recording holds

A recording, an [HttpRecordingEntry](cref:Meziantou.Framework.Http.Recording.HttpRecordingEntry), holds the method, the URI, the headers and the body of the request, and the status code, the reason phrase, the HTTP version, the headers, the body and the trailing headers of the response. The handler buffers the request body before sending it, so a body that can only be read once is still recorded.

The request is recorded as the handler received it, before the inner handler changes it. When the inner handler follows a redirect, the recording holds the URI of the request in [RequestUri](cref:Meziantou.Framework.Http.Recording.HttpRecordingEntry.RequestUri) and the URI of the last request in [FinalRequestUri](cref:Meziantou.Framework.Http.Recording.HttpRecordingEntry.FinalRequestUri). A replayed response sets the `RequestUri` of its request to the final URI, as `SocketsHttpHandler` does.

A replayed response is a new `HttpResponseMessage` built from the recording: its `RequestMessage` is the request being replayed, and its `Content-Length` is computed from the recorded body, not copied from the recorded headers. The response to a `HEAD` request has no body, so it keeps the recorded `Content-Length`, which is the length of the body that a `GET` request would get.

Only the asynchronous methods of `HttpClient` are supported: the synchronous `Send` throws a `NotSupportedException`, in every mode, without calling the service.

The handler loads the store on the first request. Call [InitializeAsync](cref:Meziantou.Framework.Http.Recording.HttpRecordingHandler.InitializeAsync) to load it earlier, for instance to see an invalid recording file fail in a test fixture rather than in the first test.

## Next steps

- [Recording modes](03-RecordingModes.md): [Record](cref:Meziantou.Framework.Http.Recording.HttpRecordingMode.Record), [Replay](cref:Meziantou.Framework.Http.Recording.HttpRecordingMode.Replay) and [Auto](cref:Meziantou.Framework.Http.Recording.HttpRecordingMode.Auto), and replaying without an inner handler.
- [Sanitizing secrets](06-SanitizingSecrets.md): remove credentials before the recordings reach your repository.
