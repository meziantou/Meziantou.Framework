using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.NodeJs.Internal;

/// <summary>A connection with a thread of the Node.js process that runs calls: the main thread, or a worker thread when <see cref="NodeJsHostOptions.WorkerThreads"/> is set.</summary>
/// <remarks>
/// Messages are newline-delimited JSON. The first message received is the handshake. Requests start with their identifier, which is unique in the host,
/// and their response starts with it. The main thread of a process that runs worker threads also sends notices, which start with their type.
/// The thread also sends the calls of the functions created for <see cref="JSCallback"/> arguments, and the release of these functions, which start with their type.
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "AvailableWaitHandle of the write lock is never used, the stream is closed by CloseAsync, and the callback cancellation has no timer")]
internal sealed class NodeJsChannel
{
    // Initial size of the buffer that receives messages. It grows to contain the largest message, and shrinks back once the message is processed.
    private const int ReadBufferSize = 16 * 1024;

    private readonly NodeJsHost _host;
    private readonly Stream _stream;
    private readonly ConcurrentDictionary<long, PendingRequest> _pendingRequests = new();
    private readonly ConcurrentDictionary<long, byte> _abandonedRequests = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly TaskCompletionSource<byte[]> _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The delegates of the functions created by the thread for JSCallback arguments, by identifier. Identifiers are never reused, so a release never removes a newer function.
    private readonly ConcurrentDictionary<long, JSCallback> _callbacks = new();
    private readonly CancellationTokenSource _callbackCancellation = new();
    private Exception? _terminationException;
    private int _abandonedCalls;
    private long _nextCallbackId;

    // The callbacks registered while serializing a message on the current thread, so they can be unregistered when the message is not sent
    [ThreadStatic]
    private static List<(NodeJsChannel Channel, long Id)>? s_registeredCallbacks;

    public NodeJsChannel(NodeJsHost host, Stream stream)
    {
        _host = host;
        _stream = stream;
    }

    public NodeJsHost Host => _host;

    /// <summary>Gets or sets the index of the worker thread, or <see langword="null"/> for the main thread and for a worker thread whose handshake is not validated yet.</summary>
    public int? Worker { get; set; }

    /// <summary>Gets or sets the generation of the worker thread: it increases each time a worker thread is restarted.</summary>
    public int Generation { get; set; }

    /// <summary>Gets the handshake, the first message sent by the thread.</summary>
    public Task<byte[]> Hello => _hello.Task;

    /// <summary>Gets a task that completes once the connection is closed and the host processed it.</summary>
    public Task ReadTask { get; private set; } = Task.CompletedTask;

    /// <summary>Gets the number of canceled calls whose response has not been received yet, so their JavaScript code may still be running.</summary>
    public int AbandonedCalls => Volatile.Read(ref _abandonedCalls);

    public bool IsTerminated => Volatile.Read(ref _terminationException) is not null;

    /// <summary>Gets the number of functions of the thread that call a <see cref="JSCallback"/>, for tests.</summary>
    internal int CallbackCount => _callbacks.Count;

    public void StartReading()
    {
        ReadTask = ReadMessagesAsync();
    }

    /// <summary>Gets a value indicating whether code that belongs to one or two calls can be stopped: a call is canceled, and the other one, if any, is canceled or completed.</summary>
    /// <param name="id">The identifier of a call, or a value that is not one when the code does not belong to a call.</param>
    /// <param name="otherId">The identifier of the other call, or 0.</param>
    public bool CanStopCode(long id, long otherId)
    {
        // A call being canceled is briefly in both collections. The host checks the process again once it is removed from the pending requests.
        if (_pendingRequests.ContainsKey(id) || _pendingRequests.ContainsKey(otherId))
            return false;

        return _abandonedRequests.ContainsKey(id) || _abandonedRequests.ContainsKey(otherId);
    }

    /// <summary>Fails the handshake, when the connection is closed before receiving it.</summary>
    public void FailHello(Exception exception) => _hello.TrySetException(exception);

    /// <summary>Closes the connection. The thread stops once its connection is closed.</summary>
    public ValueTask CloseAsync() => _stream.DisposeAsync();

    /// <summary>Fails the pending calls and the future calls of this connection.</summary>
    public void Terminate(Exception exception)
    {
        if (Interlocked.CompareExchange(ref _terminationException, exception, comparand: null) is not null)
            return;

        foreach (var (_, request) in _pendingRequests)
        {
            request.SetException(exception);
        }

        // The functions of the thread are gone. The cancellation callbacks registered by the delegates run on the thread pool,
        // so they cannot delay or interrupt the termination, and their exceptions are ignored.
        _callbacks.Clear();
        _ = _callbackCancellation.CancelAsync().ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Registers the delegate of a function created by the thread for a <see cref="JSCallback"/> argument of a message being serialized.</summary>
    /// <returns>The identifier of the function.</returns>
    public long RegisterCallback(JSCallback callback)
    {
        var id = Interlocked.Increment(ref _nextCallbackId);
        _callbacks[id] = callback;
        (s_registeredCallbacks ??= []).Add((this, id));
        return id;
    }

    private static void UnregisterCallbacks(List<(NodeJsChannel Channel, long Id)>? callbacks)
    {
        if (callbacks is null)
            return;

        foreach (var (channel, id) in callbacks)
        {
            channel._callbacks.TryRemove(id, out _);
        }
    }

    public void ThrowIfTerminated()
    {
        var exception = Volatile.Read(ref _terminationException);
        if (exception is not null)
        {
            _host.ThrowTerminationException(exception);
        }
    }

    /// <summary>Releases a value referenced by a <see cref="JSReference"/>, without waiting for the message to be sent.</summary>
    public void ReleaseReference(long referenceId)
    {
        _ = ReleaseReferenceAsync(referenceId);
    }

    /// <summary>Releases a value referenced by a <see cref="JSReference"/>. Never throws: when the thread is gone, there is nothing to release.</summary>
    public async Task ReleaseReferenceAsync(long referenceId)
    {
        if (IsTerminated)
            return;

        try
        {
            await WriteMessageAsync(writer =>
            {
                writer.WriteString("type", "release");
                writer.WriteNumber("reference", referenceId);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The connection is lost, so the thread and its values are gone
        }
    }

    /// <summary>Writes a message that has no response.</summary>
    public Task WriteMessageAsync(Action<Utf8JsonWriter> writeMessage)
    {
        return WriteMessageAsync(SerializeMessage(writeMessage, registeredCallbacks: null));
    }

    /// <summary>Writes a serialized message that has no response, then disposes it.</summary>
    private async Task WriteMessageAsync(PooledBufferWriter serializedMessage)
    {
        PooledBufferWriter? message = serializedMessage;
        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            var writeTask = WriteMessageAndReleaseLockAsync(message);
            message = null;
            await writeTask.ConfigureAwait(false);
        }
        finally
        {
            message?.Dispose();
        }
    }

    /// <summary>Sends a request and waits for its response.</summary>
    /// <param name="id">The identifier of the request, unique in the host.</param>
    public async Task<T> SendRequestAsync<T>(long id, Action<Utf8JsonWriter> writeMessage, ResultKind resultKind, ResultReader<T> readResult, CancellationToken cancellationToken)
    {
        // Capacity 0 does not allocate an array until a callback is registered
        var registeredCallbacks = new List<(NodeJsChannel Channel, long Id)>(capacity: 0);
        PooledBufferWriter? message = SerializeMessage(writer =>
        {
            writer.WriteNumber("id", id);
            switch (resultKind)
            {
                case ResultKind.Void:
                    writer.WriteString("returns", "void");
                    break;
                case ResultKind.Reference:
                    writer.WriteString("returns", "reference");
                    break;
            }

            writeMessage(writer);
        }, registeredCallbacks);

        var request = new PendingRequest<T>(readResult, hasResult: resultKind is not ResultKind.Void);
        _pendingRequests[id] = request;
        try
        {
            // Terminate sets the exception before failing pending requests, so a request added concurrently is never left pending
            ThrowIfTerminated();

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

            // Once started, the message is always written completely, as a partial message would corrupt the following ones.
            // Canceling only stops waiting for the write to complete.
            var writeTask = WriteMessageAndReleaseLockAsync(message);
            message = null;
            try
            {
                await writeTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            // On Windows, disposing the named pipe cancels the pending write, which throws OperationCanceledException
            catch (Exception ex) when ((writeTask.IsFaulted || writeTask.IsCanceled) && ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The connection is lost, e.g. because the thread exited, and the host may still be processing it (e.g. waiting for the exit code).
                // The read loop terminates the connection with the cause of the failure, which explains it better than the write error.
                await ReadTask.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                ThrowIfTerminated();
                cancellationToken.ThrowIfCancellationRequested();
                throw new NodeJsException("Cannot send the message to the Node.js process.", ex);
            }
            catch (OperationCanceledException)
            {
                // The write continues in the background. A failure means the connection is lost, which is reported by the read loop.
                _ = writeTask.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                AbandonRequest(id);
                throw;
            }

            try
            {
                return await request.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // ProcessResponse releases the value when the response arrives after this point.
                // When the response is already being processed, the value must be released here.
                if (!AbandonRequest(id) && resultKind is ResultKind.Reference)
                {
                    _ = request.Task.ContinueWith(task =>
                    {
                        if (task.Result is JSReference reference)
                        {
                            reference.Dispose();
                        }
                    }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }

                throw;
            }
        }
        finally
        {
            _pendingRequests.TryRemove(id, out _);
            if (message is not null)
            {
                // The message is not sent, so the thread never creates its functions
                UnregisterCallbacks(registeredCallbacks);
            }

            message?.Dispose();
        }
    }

    /// <summary>Stops waiting for the response of a request that was sent.</summary>
    /// <returns><see langword="false"/> when the response is already being processed.</returns>
    private bool AbandonRequest(long id)
    {
        // The request is added before being removed from the pending requests, so a response received concurrently always finds it in one of them
        _abandonedRequests[id] = 0;
        if (!_pendingRequests.TryRemove(id, out _))
        {
            _abandonedRequests.TryRemove(id, out _);
            return false;
        }

        // The call keeps running until its response arrives, and its JavaScript code may block the event loop
        Interlocked.Increment(ref _abandonedCalls);
        _host.OnRequestAbandoned();

        // Aborts the AbortSignal of the call, so its JavaScript code can stop
        _ = CancelRequestAsync(id);
        return true;
    }

    /// <summary>Tells the thread that a call is canceled. Never throws: when the thread is gone, the call no longer runs.</summary>
    private async Task CancelRequestAsync(long id)
    {
        if (IsTerminated)
            return;

        try
        {
            await WriteMessageAsync(writer =>
            {
                writer.WriteString("type", "cancel");
                writer.WriteNumber("call", id);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The connection is lost, so the thread and its calls are gone
        }
    }

    /// <summary>Serializes a message. The caller must dispose the returned buffer, or pass it to <see cref="WriteMessageAndReleaseLockAsync"/>.</summary>
    /// <param name="writeMessage">Writes the properties of the message.</param>
    /// <param name="registeredCallbacks">Receives the callbacks registered by the message, to unregister them when it is not sent.</param>
    private static PooledBufferWriter SerializeMessage(Action<Utf8JsonWriter> writeMessage, List<(NodeJsChannel Channel, long Id)>? registeredCallbacks)
    {
        var previousCallbacks = s_registeredCallbacks;
        s_registeredCallbacks = registeredCallbacks;
        try
        {
            return SerializeMessage(writeMessage);
        }
        catch
        {
            UnregisterCallbacks(s_registeredCallbacks);
            throw;
        }
        finally
        {
            s_registeredCallbacks = previousCallbacks;
        }
    }

    private static PooledBufferWriter SerializeMessage(Action<Utf8JsonWriter> writeMessage)
    {
        var buffer = new PooledBufferWriter();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, NodeJsHost.MessageWriterOptions))
            {
                writer.WriteStartObject();
                writeMessage(writer);
                writer.WriteEndObject();
            }

            // Messages are separated by line breaks. Utf8JsonWriter escapes them in strings, but raw JSON written by a custom converter can contain them as whitespace.
            if (buffer.WrittenMemory.Span.Contains((byte)'\n'))
            {
                var minified = Minify(buffer.WrittenMemory);
                buffer.Dispose();
                buffer = minified;
            }

            buffer.Write("\n"u8);
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private static PooledBufferWriter Minify(ReadOnlyMemory<byte> json)
    {
        var buffer = new PooledBufferWriter();
        try
        {
            using (var document = JsonDocument.Parse(json, NodeJsHost.UnlimitedDepthDocumentOptions))
            using (var writer = new Utf8JsonWriter(buffer, NodeJsHost.MessageWriterOptions))
            {
                document.WriteTo(writer);
            }

            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>Writes a message, then releases the write lock and the message buffer.</summary>
    private async Task WriteMessageAndReleaseLockAsync(PooledBufferWriter message)
    {
        try
        {
            await _stream.WriteAsync(message.WrittenMemory, CancellationToken.None).ConfigureAwait(false);
            await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
            message.Dispose();
        }
    }

    // Whatever the reason why the connection cannot be read anymore, the host is notified, as the pending calls would never complete
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The exception is reported to the callers")]
    private async Task ReadMessagesAsync()
    {
        Exception? error = null;

        // Messages are read as UTF-8 bytes and parsed in place, so a large result is not converted to a string, and only the parsed result is allocated.
        // Messages are separated by a line break, which JSON.stringify never writes in a value.
        byte[] buffer = [];
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
            var messageStart = 0;
            var dataEnd = 0;
            while (true)
            {
                if (dataEnd == buffer.Length)
                {
                    if (messageStart > 0)
                    {
                        // Move the incomplete message to the start of the buffer
                        buffer.AsSpan(messageStart, dataEnd - messageStart).CopyTo(buffer);
                        dataEnd -= messageStart;
                        messageStart = 0;
                    }
                    else
                    {
                        // The buffer grows exponentially, so a large message is copied a constant number of times on average
                        if (buffer.Length == Array.MaxLength)
                            throw new InvalidOperationException("The message is too large.");

                        var newBuffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(buffer.Length * 2L, Array.MaxLength));
                        buffer.AsSpan(0, dataEnd).CopyTo(newBuffer);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = newBuffer;
                    }
                }

                _host.TestHooks?.Reading?.Invoke();
                var bytesRead = await _stream.ReadAsync(buffer.AsMemory(dataEnd)).ConfigureAwait(false);
                if (bytesRead is 0)
                    break;

                // Only the new bytes are searched for line breaks, so a message split into many chunks is read in linear time
                var searchStart = dataEnd;
                dataEnd += bytesRead;
                int index;
                while ((index = buffer.AsSpan(searchStart, dataEnd - searchStart).IndexOf((byte)'\n')) >= 0)
                {
                    var messageEnd = searchStart + index;
                    var message = buffer.AsSpan(messageStart, messageEnd - messageStart);

                    // The first message is the handshake, validated by the host
                    if (!_hello.Task.IsCompleted)
                    {
                        _hello.TrySetResult(message.ToArray());
                    }
                    else
                    {
                        ProcessMessage(message);
                    }

                    messageStart = searchStart = messageEnd + 1;
                }

                if (messageStart == dataEnd)
                {
                    messageStart = dataEnd = 0;

                    // Do not keep the large buffer needed by a large message
                    if (buffer.Length > ReadBufferSize)
                    {
                        var largeBuffer = buffer;
                        buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
                        ArrayPool<byte>.Shared.Return(largeBuffer);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            if (buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        await _host.OnChannelClosedAsync(this, error).ConfigureAwait(false);
        _hello.TrySetException(new IOException("The connection was closed before the handshake."));
    }

    // Responses always start with the identifier of the request, followed by at most one property: {"id":1,"result":...}
    private void ProcessMessage(ReadOnlySpan<byte> message)
    {
        var reader = new Utf8JsonReader(message);
        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject ||
            !reader.Read() || reader.TokenType is not JsonTokenType.PropertyName)
        {
            throw new JsonException("The response does not start with the identifier of the request.");
        }

        if (reader.ValueTextEquals("type"u8))
        {
            if (!reader.Read() || reader.TokenType is not JsonTokenType.String)
                throw new JsonException("The type of the message is invalid.");

            if (reader.ValueTextEquals("callback"u8))
            {
                ProcessCallbackCall(message);
            }
            else if (reader.ValueTextEquals("releaseCallback"u8))
            {
                var root = JsonElement.Parse(message);
                _callbacks.TryRemove(root.GetProperty("callback").GetInt64(), out _);
            }
            else
            {
                _host.OnNotice(this, message);
            }

            return;
        }

        if (!reader.ValueTextEquals("id"u8) || !reader.Read())
            throw new JsonException("The response does not start with the identifier of the request.");

        var id = reader.GetInt64();
        if (!reader.Read())
            throw new JsonException("The response is incomplete.");

        // A void call has no result
        if (reader.TokenType is JsonTokenType.EndObject)
        {
            if (TryRemoveRequest(id, out var request))
            {
                request.SetNoResult();
            }

            return;
        }

        if (reader.TokenType is not JsonTokenType.PropertyName)
            throw new JsonException("The response is invalid.");

        // The value is the rest of the message, so it is parsed only once, directly by the reader of the request.
        // Parsing fails when the value is not exactly one JSON value, for instance when another property follows.
        var valueEnd = message.LastIndexOf((byte)'}');
        if (valueEnd < reader.BytesConsumed)
            throw new JsonException("The response is incomplete.");

        var value = message[(int)reader.BytesConsumed..valueEnd];

        // A request is only removed once the response is known to be valid, so it is never left pending when the connection is terminated.
        // Reading the result cannot terminate the connection, as its failure is reported to the caller.
        if (reader.ValueTextEquals("result"u8) || reader.ValueTextEquals("reference"u8))
        {
            if (TryRemoveRequest(id, out var request))
            {
                request.SetResult(value);
            }
            else if (reader.ValueTextEquals("reference"u8))
            {
                // The value kept for the caller is no longer needed
                ReleaseReference(NodeJsHost.ReadReferenceId(value));
            }
        }
        else if (reader.ValueTextEquals("error"u8))
        {
            var exception = CreateJavaScriptException(JsonElement.Parse(value));
            if (TryRemoveRequest(id, out var request))
            {
                request.SetException(exception);
            }
        }
        else
        {
            throw new JsonException("The response contains an unexpected property.");
        }
    }

    // {"type":"callback","call":1,"callback":2,"args":[...]}: a function created for a JSCallback argument is called
    private void ProcessCallbackCall(ReadOnlySpan<byte> message)
    {
        var root = JsonElement.Parse(message, NodeJsHost.UnlimitedDepthDocumentOptions);
        var call = root.GetProperty("call").GetInt64();
        var callbackId = root.GetProperty("callback").GetInt64();
        var arguments = root.GetProperty("args").EnumerateArray().ToArray();

        // The delegate is found before processing the next message, which may release the function once the call is sent
        _callbacks.TryGetValue(callbackId, out var callback);

        // The delegate runs on the thread pool, so it does not block the messages of the other calls.
        // It does not inherit the context of the read loop, which is the context of the code that started the host.
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(() => InvokeCallbackAsync(call, callback, arguments));
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The exception of the delegate is reported to the JavaScript code")]
    private async Task InvokeCallbackAsync(long call, JSCallback? callback, JsonElement[] arguments)
    {
        // The calls made by the delegate do not wait for the concurrency limit held by the call waiting for it
        var scope = ConcurrencyScope.Start(_host);

        JsonNode? result = null;
        Exception? error = null;
        try
        {
            if (callback is null)
                throw new InvalidOperationException("The callback does not exist or was released.");

            result = await callback.InvokeAsync(arguments, _callbackCancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            scope.Complete();
        }

        if (IsTerminated)
            return;

        try
        {
            await WriteMessageAsync(SerializeCallbackResult(call, result, error)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The connection is lost, so the thread and its pending calls are gone
        }
    }

    // The JavaScript promise would never complete without a result, so what cannot be serialized is replaced by an error that can be
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The exception is reported to the JavaScript code")]
    private PooledBufferWriter SerializeCallbackResult(long call, JsonNode? result, Exception? error)
    {
        if (error is null)
        {
            try
            {
                return SerializeMessage(writer =>
                {
                    WriteCallbackResultStart(writer, call);
                    ArgumentWriter.Write(writer, this, [result]);
                }, registeredCallbacks: null);
            }
            catch (Exception ex)
            {
                // The result cannot be serialized, e.g. it contains a disposed reference
                error = ex;
            }
        }

        try
        {
            return SerializeCallbackError(call, error, error.Message);
        }
        catch (Exception)
        {
            // Exception.Message is user code that can throw, and the message can be too large to be sent
            return SerializeCallbackError(call, error, "The message of the exception cannot be sent to the Node.js process.");
        }
    }

    private static PooledBufferWriter SerializeCallbackError(long call, Exception error, string message)
    {
        return SerializeMessage(writer =>
        {
            WriteCallbackResultStart(writer, call);
            writer.WriteStartObject("error");
            writer.WriteString("name", error.GetType().Name);
            writer.WriteString("message", message);
            writer.WriteEndObject();
        }, registeredCallbacks: null);
    }

    private static void WriteCallbackResultStart(Utf8JsonWriter writer, long call)
    {
        writer.WriteString("type", "callbackResult");
        writer.WriteNumber("call", call);
    }

    // The cause of the error, if any, is the inner exception. The depth of the causes is bounded by the Node.js process.
    private static NodeJsException CreateJavaScriptException(JsonElement error)
    {
        var name = GetStringOrNull(error, "name");
        var message = GetStringOrNull(error, "message");
        var cause = error.TryGetProperty("cause", out var causeElement) && causeElement.ValueKind is JsonValueKind.Object ? CreateJavaScriptException(causeElement) : null;
        return new NodeJsException(name is null ? message ?? "" : $"{name}: {message}", name, GetStringOrNull(error, "stack"), GetStringOrNull(error, "code"), cause);

        static string? GetStringOrNull(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
        }
    }

    /// <summary>Removes the request answered by a response.</summary>
    /// <returns><see langword="false"/> when the caller stopped waiting (see <see cref="AbandonRequest"/>).</returns>
    private bool TryRemoveRequest(long id, [NotNullWhen(true)] out PendingRequest? request)
    {
        if (_pendingRequests.TryRemove(id, out request))
            return true;

        // The caller stopped waiting, and the call is no longer running
        if (_abandonedRequests.TryRemove(id, out _))
        {
            Interlocked.Decrement(ref _abandonedCalls);
        }

        return false;
    }
}
