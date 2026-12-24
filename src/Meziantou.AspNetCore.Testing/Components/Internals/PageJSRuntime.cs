using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// Calls the JavaScript functions of the page, as <c>Microsoft.JSInterop.js</c> does in a browser: the arguments and the
/// results are JSON, the element references are the elements whose <c>_bl_</c> attribute matches, and the .NET object
/// references can be called back with <c>invokeMethodAsync()</c>. The test host uses it too when the page runs no JavaScript,
/// to call the .NET methods that the components expect the scripts of Blazor to call.
/// </summary>
internal sealed class PageJSRuntime : JSRuntime
{
    private const string HelperScript = """
        globalThis.__mfBlazor ??= (() => {
          const host = globalThis.__mfBlazorHost;
          const objects = new Map([[0, globalThis]]);
          let nextObjectId = 1;
          const pendingDotNetCalls = new Map();
          const dotNetStreams = new Map();
          const createDotNetObject = id => ({
            invokeMethodAsync: (method, ...args) => beginInvokeDotNet(null, method, id, args),
            invokeMethod: () => { throw new Error('Synchronous calls to .NET are not supported'); },
            dispose: () => { beginInvokeDotNet(null, '__Dispose', id, []); },
            serializeAsArg: () => ({ __dotNetObject: id }),
          });
          // The stream can be sent before or after the script reads the argument
          const getDotNetStream = id => {
            let entry = dotNetStreams.get(id);
            if (!entry) {
              entry = Promise.withResolvers();
              entry.promise.catch(() => {});
              dotNetStreams.set(id, entry);
            }
            return entry;
          };
          const createDotNetStream = id => {
            const { promise } = getDotNetStream(id);
            return {
              arrayBuffer: () => promise.then(bytes => bytes.buffer),
              stream: () => promise.then(bytes => new Blob([bytes]).stream()),
            };
          };
          const revive = (key, value) => {
            if (value && typeof value === 'object') {
              if (typeof value.__internalId === 'string') return document.querySelector('[_bl_' + value.__internalId + ']');
              if (typeof value.__jsObjectId === 'number') return objects.get(value.__jsObjectId);
              if (typeof value.__dotNetObject === 'number') return createDotNetObject(value.__dotNetObject);
              if (typeof value.__dotNetStream === 'number') return createDotNetStream(value.__dotNetStream);
              if (typeof value['__byte[]'] === 'number') return host.takeByteArray(value['__byte[]']);
            }
            return value;
          };
          // The byte arrays are sent before the JSON that refers to them
          const stringify = value => {
            let byteArrayCount = 0;
            return JSON.stringify(value, (key, item) => {
              if (item instanceof Uint8Array) {
                host.sendByteArray(byteArrayCount, item);
                return { '__byte[]': byteArrayCount++ };
              }
              return item && typeof item === 'object' && typeof item.serializeAsArg === 'function' ? item.serializeAsArg() : item;
            });
          };
          const beginInvokeDotNet = (assembly, method, objectId, args) => new Promise((resolve, reject) => {
            const json = stringify(args);
            const callId = host.createCallId();
            pendingDotNetCalls.set(callId, { resolve, reject });
            host.beginInvokeDotNet(callId, assembly, method, objectId, json);
          });
          const formatError = error => error instanceof Error ? error.message + '\n' + error.stack : String(error);
          const resolveMember = (identifier, target) => {
            let owner = target;
            let value = target;
            for (const part of identifier.split('.')) {
              owner = value;
              value = value?.[part];
              if (value === undefined) throw new Error("Could not find '" + identifier + "' ('" + part + "' was undefined).");
            }
            return { owner, value };
          };
          const findDescriptor = (object, name) => {
            for (let current = Object(object); current; current = Object.getPrototypeOf(current)) {
              const descriptor = Object.getOwnPropertyDescriptor(current, name);
              if (descriptor) return descriptor;
            }
          };
          const resolveOwner = (identifier, target) => {
            const parts = identifier.split('.');
            const name = parts.pop();
            return { owner: parts.length ? resolveMember(parts.join('.'), target).value : target, name };
          };
          const getProperty = (identifier, target) => {
            const { owner, name } = resolveOwner(identifier, target);
            const descriptor = findDescriptor(owner, name);
            if (!(name in Object(owner)) || (descriptor && !('value' in descriptor) && !descriptor.get)) throw new Error("The property '" + identifier + "' is not defined or is not readable.");
            return owner[name];
          };
          const setProperty = (identifier, target, value) => {
            const { owner, name } = resolveOwner(identifier, target);
            const descriptor = findDescriptor(owner, name);
            const isWritable = descriptor ? descriptor.writable || descriptor.set : name in Object(owner) || Object.isExtensible(owner);
            if (!isWritable) throw new Error("The property '" + identifier + "' is not writable.");
            owner[name] = value;
          };
          const createJSObjectReference = value => {
            if (value === null || value === undefined) return { __jsObjectId: -1 };
            if (typeof value !== 'object' && typeof value !== 'function') throw new Error("Cannot create a JSObjectReference from the value '" + value + "'.");
            const id = nextObjectId++;
            objects.set(id, value);
            return { __jsObjectId: id };
          };
          const createJSStreamReference = value => {
            const length = value instanceof Blob ? value.size : value instanceof ArrayBuffer || ArrayBuffer.isView(value) ? value.byteLength : undefined;
            if (length === undefined) throw new Error('Supplied value is not a typed array or blob.');
            return { ...createJSObjectReference(value), __jsStreamReferenceLength: length };
          };
          const convertResult = (value, resultType) => {
            switch (resultType) {
              case 'JSObjectReference': return createJSObjectReference(value);
              case 'JSStreamReference': return createJSStreamReference(value);
              case 'JSVoidResult': return null;
              default: return value;
            }
          };
          globalThis.DotNet ??= {
            invokeMethodAsync: (assembly, method, ...args) => beginInvokeDotNet(assembly, method, 0, args),
            invokeMethod: () => { throw new Error('Synchronous calls to .NET are not supported'); },
            createJSObjectReference,
            createJSStreamReference,
            disposeJSObjectReference: reference => { objects.delete(reference?.__jsObjectId); },
            disposeJSObjectReferenceById: id => { objects.delete(id); },
          };
          return {
            async readStream(value) {
              if (value instanceof Blob) return new Uint8Array(await value.arrayBuffer());
              return value instanceof ArrayBuffer ? new Uint8Array(value) : new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
            },
            supplyDotNetStream(id, bytesId, error) {
              const { resolve, reject } = getDotNetStream(id);
              if (error === null) resolve(host.takeByteArray(bytesId));
              else reject(new Error(error));
            },
            invoke(taskId, identifier, argsJson, resultType, targetInstanceId, callType) {
              let result;
              try {
                const args = argsJson ? JSON.parse(argsJson, revive) : [];
                const target = objects.get(targetInstanceId);
                if (identifier === 'import' && targetInstanceId === 0) {
                  result = import(new URL(args[0], document.baseURI).href);
                } else if (callType === 'ConstructorCall') {
                  const { value } = resolveMember(identifier, target);
                  result = new value(...args);
                } else if (callType === 'GetValue') {
                  result = getProperty(identifier, target);
                } else if (callType === 'SetValue') {
                  setProperty(identifier, target, args[0]);

                  // .NET reads the result as a value of the type of the property
                  result = args[0];
                } else {
                  const { owner, value } = resolveMember(identifier, target);
                  if (typeof value !== 'function') throw new Error("The value '" + identifier + "' is not a function.");
                  result = value.apply(owner, args);
                }
              } catch (error) {
                host.endInvokeJS(JSON.stringify([taskId, false, formatError(error)]));
                return;
              }
              Promise.resolve(result).then(
                value => {
                  let json;
                  try { json = stringify([taskId, true, convertResult(value, resultType)]); }
                  catch (error) { json = JSON.stringify([taskId, false, formatError(error)]); }
                  host.endInvokeJS(json);
                },
                error => host.endInvokeJS(JSON.stringify([taskId, false, formatError(error)])));
            },
            endInvokeDotNet(callId, success, resultOrError) {
              const call = pendingDotNetCalls.get(callId);
              if (!call) return;
              pendingDotNetCalls.delete(callId);
              if (success) call.resolve(resultOrError ? JSON.parse(resultOrError, revive) : null);
              else call.reject(new Error(resultOrError));
            },
          };
        })();
        """;

    private readonly ComponentScriptEngine? _engine;
    private readonly Func<BrowsingContext> _browsingContext;
    private readonly EventLoopDispatcher _dispatcher;
    private readonly PendingWork _pendingWork;

    // The functions of the helper script, which is evaluated once in each window
    private readonly ConditionalWeakTable<Window, PageFunctions> _pageFunctions = [];

    // The byte arrays that .NET sends, until the script reads them
    private readonly ConcurrentDictionary<int, byte[]> _byteArrays = new();

    // The calls to .NET, by the scripts of the page and by the test host
    private readonly ConcurrentDictionary<string, DotNetCall> _dotNetCalls = new(StringComparer.Ordinal);
    private long _nextCallId;

    // The ids of the byte arrays of the streams are negative: the ids of JSRuntime are positive
    private int _nextStreamBytesId;

    public PageJSRuntime(ComponentScriptEngine? engine, Func<BrowsingContext> browsingContext, EventLoopDispatcher dispatcher, PendingWork pendingWork, ComponentJSInterop interop)
    {
        _engine = engine;
        _browsingContext = browsingContext;
        _dispatcher = dispatcher;
        _pendingWork = pendingWork;
        JsonSerializerOptions.Converters.Insert(0, new TestJSObjectReferenceConverter(this, interop));
        JsonSerializerOptions.Converters.Add(new ElementReferenceJsonConverter());
        engine?.Runtime = this;
    }

    /// <summary>Gets a value indicating whether the page runs JavaScript.</summary>
    [MemberNotNullWhen(true, nameof(_engine))]
    public bool IsJavaScriptEnabled => _engine is not null;

    protected override void BeginInvokeJS(long taskId, string identifier, string? argsJson, JSCallResultType resultType, long targetInstanceId)
        => BeginInvoke(taskId, identifier, argsJson, resultType, targetInstanceId, JSCallType.FunctionCall);

    protected override void BeginInvokeJS(in JSInvocationInfo invocationInfo)
        => BeginInvoke(invocationInfo.AsyncHandle, invocationInfo.Identifier, invocationInfo.ArgsJson, invocationInfo.ResultType, invocationInfo.TargetInstanceId, invocationInfo.CallType);

    private void BeginInvoke(long taskId, string identifier, string? argsJson, JSCallResultType resultType, long targetInstanceId, JSCallType callType)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            try
            {
                var window = _browsingContext().Window;
                CallPage(window, GetPageFunctions(window).Invoke,
                    (double)taskId,
                    identifier,
                    argsJson is null ? JsValue.Null : (JsValue)argsJson,
                    resultType.ToString(),
                    (double)targetInstanceId,
                    callType.ToString());
            }
            catch (Exception ex)
            {
                // The script did not run to its end (for instance, it exceeds the timeout of the engine)
                OnEndInvokeJS(JsonSerializer.Serialize(new object[] { taskId, false, ex.Message }));
            }
        });
    }

    protected override void EndInvokeDotNet(DotNetInvocationInfo invocationInfo, in DotNetInvocationResult invocationResult)
    {
        if (invocationInfo.CallId is not { } callId || !_dotNetCalls.TryRemove(callId, out var call))
            return;

        var success = invocationResult.Success;
        var exception = invocationResult.Exception;
        if (call.Window is { } window)
        {
            var payload = success ? invocationResult.ResultJson : exception?.ToString();
            _ = _dispatcher.InvokeAsync(() =>
            {
                // The caller is gone when the page navigated to another document
                if (ReferenceEquals(window, _browsingContext().Window))
                {
                    CallPage(window, GetPageFunctions(window).EndInvokeDotNet, callId, success, payload is null ? JsValue.Null : (JsValue)payload);
                }
            });
        }
        else if (success)
        {
            call.Completion?.TrySetResult();
        }
        else
        {
            call.Completion?.TrySetException(exception ?? new InvalidOperationException(invocationResult.ErrorKind));
        }
    }

    protected override void SendByteArray(int id, byte[] data) => _byteArrays[id] = data;

    protected override async Task TransmitStreamAsync(long streamId, DotNetStreamReference dotNetStreamReference)
    {
        byte[]? bytes = null;
        string? error = null;
        try
        {
            using var buffer = new MemoryStream();
            await dotNetStreamReference.Stream.CopyToAsync(buffer).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            if (!dotNetStreamReference.LeaveOpen)
            {
                await dotNetStreamReference.Stream.DisposeAsync().ConfigureAwait(false);
            }
        }

        // The arguments of the call are still being serialized when the stream is in memory: the page gets the stream later
        _dispatcher.Post(() =>
        {
            var bytesId = 0;
            if (bytes is not null)
            {
                bytesId = --_nextStreamBytesId;
                _byteArrays[bytesId] = bytes;
            }

            var window = _browsingContext().Window;
            CallPage(window, GetPageFunctions(window).SupplyDotNetStream, (double)streamId, (double)bytesId, error is null ? JsValue.Null : (JsValue)error);
        });
    }

    protected override async Task<Stream> ReadJSDataAsStreamAsync(IJSStreamReference jsStreamReference, long totalLength, CancellationToken cancellationToken = default)
    {
        var bytes = await InvokeAsync<byte[]>("__mfBlazor.readStream", cancellationToken, [jsStreamReference]).ConfigureAwait(false);
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>Waits for work that the next frames of the page complete.</summary>
    /// <param name="task">The task. It never fails.</param>
    /// <param name="description">Describes the task in the error of a wait that times out.</param>
    public void WaitForFrame(Task task, string description)
    {
        // With the clock of a test, the next frame comes when the test advances the clock: the page is idle until then
        if (_browsingContext().EventLoop.TimeProvider == TimeProvider.System)
        {
            _pendingWork.Track(task, description);
        }
    }

    /// <summary>Calls a method of a <see cref="DotNetObjectReference{TValue}"/>, as <c>invokeMethodAsync()</c> does in a script.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="methodIdentifier">The identifier of the <see cref="JSInvokableAttribute"/> method.</param>
    /// <param name="description">Describes the call in the error of a wait that times out.</param>
    /// <param name="arguments">The arguments.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The arguments are the ones of the components of Blazor")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The arguments are the ones of the components of Blazor")]
    public void InvokeDotNet(object reference, string methodIdentifier, string description, params object?[] arguments)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(reference, reference.GetType(), JsonSerializerOptions));
        var objectId = json.RootElement.GetProperty("__dotNetObject").GetInt64();
        var callId = CreateCallId();
        var completion = new TaskCompletionSource();
        BeginInvokeDotNet(new DotNetCall(Window: null, completion), new DotNetInvocationInfo(assemblyName: null, methodIdentifier, objectId, callId), JsonSerializer.Serialize(arguments, JsonSerializerOptions));
        _pendingWork.TrackAndObserve(completion.Task, description);
    }

    internal string CreateCallId() => Interlocked.Increment(ref _nextCallId).ToString(CultureInfo.InvariantCulture);

    internal byte[]? TakeByteArray(int id) => _byteArrays.TryRemove(id, out var bytes) ? bytes : null;

    internal void OnReceiveByteArray(int id, byte[] bytes) => DotNetDispatcher.ReceiveByteArray(this, id, bytes);

    internal void OnEndInvokeJS(string json) => DotNetDispatcher.EndInvokeJS(this, json);

    internal void OnBeginInvokeDotNet(string callId, string? assemblyName, string methodIdentifier, long dotNetObjectId, string argsJson)
    {
        // The page does not wait for the method: the script decides, and it gets the exceptions
        BeginInvokeDotNet(new DotNetCall(_browsingContext().Window, Completion: null), new DotNetInvocationInfo(assemblyName, methodIdentifier, dotNetObjectId, callId), argsJson);
    }

    private void BeginInvokeDotNet(DotNetCall call, in DotNetInvocationInfo invocationInfo, string argsJson)
    {
        _dotNetCalls[invocationInfo.CallId!] = call;

        // The tasks of the event loop have no synchronization context: the continuations of the method must run on the event loop
        using (_dispatcher.Enter())
        {
            DotNetDispatcher.BeginInvokeDotNet(this, invocationInfo, argsJson);
        }
    }

    private PageFunctions GetPageFunctions(Window window)
    {
        if (!_pageFunctions.TryGetValue(window, out var functions))
        {
            var engine = _engine ?? throw new InvalidOperationException("The page does not run JavaScript");
            engine.Evaluate(window, HelperScript);
            functions = new PageFunctions(
                Invoke: engine.Evaluate(window, "globalThis.__mfBlazor.invoke"),
                EndInvokeDotNet: engine.Evaluate(window, "globalThis.__mfBlazor.endInvokeDotNet"),
                SupplyDotNetStream: engine.Evaluate(window, "globalThis.__mfBlazor.supplyDotNetStream"));
            _pageFunctions.Add(window, functions);
        }

        return functions;
    }

    private void CallPage(Window window, JsValue function, params ReadOnlySpan<JsValue> arguments) => _engine!.Call(window, function, JsValue.Undefined, arguments);

    /// <summary>A call to .NET.</summary>
    /// <param name="Window">The window of the script that gets the result, or null for a call of the test host.</param>
    /// <param name="Completion">Completed when the result of a call of the test host is available, or null for a call of a script.</param>
    private sealed record DotNetCall(Window? Window, TaskCompletionSource? Completion);

    private sealed record PageFunctions(JsValue Invoke, JsValue EndInvokeDotNet, JsValue SupplyDotNetStream);

    private sealed class ElementReferenceJsonConverter : JsonConverter<ElementReference>
    {
        public override ElementReference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string? id = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("__internalId"u8))
                {
                    reader.Read();
                    id = reader.GetString();
                }
                else
                {
                    reader.Skip();
                }
            }

            return new ElementReference(id ?? throw new JsonException("The element reference has no __internalId"));
        }

        public override void Write(Utf8JsonWriter writer, ElementReference value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("__internalId", value.Id);
            writer.WriteEndObject();
        }
    }
}
