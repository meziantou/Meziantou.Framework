using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Compression;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The Streams Standard (https://streams.spec.whatwg.org/), implemented in JavaScript (Streams.js): the promises and the
// microtasks of the algorithms are the ones of the engine. The script is evaluated in a realm when one of its interfaces
// is first used.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    /// <summary>The interfaces defined by Streams.js, exposed on the global object.</summary>
    internal static readonly string[] StreamInterfaceNames =
    [
        "ReadableStream",
        "ReadableStreamDefaultReader",
        "ReadableStreamBYOBReader",
        "ReadableStreamDefaultController",
        "ReadableByteStreamController",
        "ReadableStreamBYOBRequest",
        "WritableStream",
        "WritableStreamDefaultWriter",
        "WritableStreamDefaultController",
        "TransformStream",
        "TransformStreamDefaultController",
        "ByteLengthQueuingStrategy",
        "CountQueuingStrategy",
        "TextEncoderStream",
        "TextDecoderStream",
        "CompressionStream",
        "DecompressionStream",
    ];

    private static string? s_streamsScript;
    private TValue? _streams;

    private void DefineStreamGlobals()
    {
        foreach (var name in StreamInterfaceNames)
        {
            if (!IsInterfaceEnabled(name))
                continue;

            Adapter.DefineLazyDataProperty(Global, Key(name), () => Adapter.Get(GetStreams(), Key(name)), writable: true, enumerable: false, configurable: true);
        }
    }

    /// <summary>Returns the object returned by Streams.js in this realm: the interface objects and the platform hooks.</summary>
    private TValue GetStreams()
    {
        if (_streams is { } streams)
            return streams;

        return Adapter.RunInRealm(EngineRealm, () =>
        {
            if (_streams is { } existing)
                return existing;

            var script = s_streamsScript ??= LoadEmbeddedScript("Meziantou.Framework.WebPlatform.Scripting.WebIdl.Streams.js");
            var adapter = Adapter;
            var interfaces = CreateObject();
            foreach (var name in (ReadOnlySpan<string>)["AbortController", "AbortSignal", "TextEncoder", "TextDecoder"])
            {
                Adapter.Set(interfaces, Key(name), GetInterfaceObject(name));
            }

            var hooks = CreateObject();
            Adapter.Set(hooks, Key("interfaces"), interfaces);
            Adapter.Set(hooks, Key("intrinsics"), BuiltInIntrinsics);
            Adapter.Set(hooks, Key("internals"), Agent.StreamInternals ??= CreateInternalSlotMap());
            Adapter.Set(hooks, Key("members"), GetBuiltInScriptMembers("AbortController.signal", "AbortController.abort", "AbortSignal.aborted", "AbortSignal.reason", "TextDecoder.encoding", "TextDecoder.fatal", "TextDecoder.ignoreBOM", "TextDecoder.decode"));
            Adapter.Set(hooks, Key("SharedArrayBuffer"), SharedArrayBufferConstructor ?? Adapter.Undefined);

            // https://dom.spec.whatwg.org/#abortsignal-add: returns a function that removes the algorithm
            Adapter.Set(hooks, Key("addAbortAlgorithm"), adapter.CreateFunction("addAbortAlgorithm", 2, (_, args) =>
            {
                var signal = (AbortSignal)Unwrap(args[0])!;
                var callback = args[1];
                var algorithm = signal.AddAbortAlgorithm(() => adapter.Call(callback, adapter.Undefined, []));
                return adapter.CreateFunction("removeAbortAlgorithm", 0, (_, _) =>
                {
                    algorithm?.Remove();
                    return adapter.Undefined;
                });
            }));
            // https://webidl.spec.whatwg.org/#dfn-callback-context: the callback converted now runs with the incumbent settings object
            // of the conversion (prepare to run a callback), not the one of the code that runs the stream operation
            Adapter.Set(hooks, Key("bindCallbackContext"), adapter.CreateFunction("bindCallbackContext", 1, (_, args) =>
            {
                var callback = args[0];
                if (GetIncumbentGlobal() is not { } callbackContext)
                    return callback;

                return adapter.CreateFunction("", 0, (thisValue, arguments) =>
                {
                    using var scope = PrepareToRunCallback(callbackContext);
                    return adapter.Call(callback, thisValue, arguments);
                });
            }));
            Adapter.Set(hooks, Key("createCompressionContext"), adapter.CreateFunction("createCompressionContext", 2, (_, args) => CreateCompressionContext(CompressionFormats.Parse(Adapter.ToString(args[0]))!.Value, Adapter.ToBoolean(args[1]))));
            Adapter.Set(hooks, Key("utf8Encode"), adapter.CreateFunction("utf8Encode", 1, (_, args) => EncodeUtf8(args[0])));
            Adapter.Set(hooks, Key("structuredClone"), adapter.CreateFunction("structuredClone", 1, (_, args) => StructuredDeserialize(StructuredSerialize(args[0], transferList: null))));
            Adapter.Set(hooks, Key("crossRealm"), CreateCrossRealmHooks());
            Adapter.Set(hooks, Key("webTransport"), CreateWebTransportHooks());

            var result = Adapter.Call(EvaluateBuiltIn(script), Adapter.Undefined, [hooks]);
            _streams = result;
            return result;
        });
    }

    /// <summary>Encodes a string, whose lone surrogates are replaced with U+FFFD, to a new Uint8Array.</summary>
    private TValue EncodeUtf8(TValue value)
    {
        var text = Adapter.ToString(value);
        RunningScript.EnsureCanAllocate(text.Length);
        return FromBuffer(JsBufferKind.Uint8Array, System.Text.Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Creates the compression context of a CompressionStream or a DecompressionStream (https://compression.spec.whatwg.org/):
    /// an object whose transform(chunk) and flush() functions return the output as an array of Uint8Array objects, and
    /// whose hasTrailingInput() function tells whether the end of the compressed input has been reached before the end of
    /// the last chunk. The invalid chunks and the invalid compressed data are TypeErrors.
    /// </summary>
    private TValue CreateCompressionContext(CompressionFormat format, bool decompress)
    {
        var adapter = Adapter;
#pragma warning disable CA2000 // The contexts are disposed when their stream is flushed or the input is invalid; the native state of an abandoned stream is released by its finalizer
        var compressor = decompress ? null : new Compressor(format);
        var decompressor = decompress ? Decompressor.Create(format) : null;
#pragma warning restore CA2000
        var context = CreateObject();

        SetMember(context, "transform", adapter.CreateFunction("transform", 1, (_, args) =>
        {
            var chunk = ToBufferSource(args[0], BufferSourceKinds, allowShared: false, "BufferSource");
            return CollectOutput(onOutput =>
            {
                if (compressor is not null)
                {
                    onOutput(compressor.Compress(chunk.Bytes.Span));
                }
                else
                {
                    decompressor!.Decompress(chunk.Bytes.Span, onOutput);
                }
            });
        }));
        SetMember(context, "flush", adapter.CreateFunction("flush", 0, (_, _) => CollectOutput(onOutput =>
        {
            if (compressor is not null)
            {
                onOutput(compressor.Finish());
            }
            else
            {
                decompressor!.Finish();
            }
        })));
        SetMember(context, "hasTrailingInput", adapter.CreateFunction("hasTrailingInput", 0, (_, _) => adapter.FromBoolean(decompressor is { HasTrailingInput: true })));
        return context;

        // Creates the Uint8Array objects (of 64 KiB at most) of the output while it is produced: the engine counts their memory, and
        // stops the script when they exceed its limit
        TValue CollectOutput(Action<Decompressor.OutputHandler> process)
        {
            var chunks = new List<TValue>();
            var completed = false;
            try
            {
                process(output =>
                {
                    while (!output.IsEmpty)
                    {
                        var length = Math.Min(output.Length, Decompressor.OutputChunkSize);
                        RunningScript.InterruptCheck?.Invoke();
                        RunningScript.EnsureCanAllocate(length);
                        chunks.Add(FromBuffer(JsBufferKind.Uint8Array, output[..length].ToArray()));
                        output = output[length..];
                    }
                });
                completed = true;
            }
            catch (InvalidDataException ex)
            {
                throw CreateTypeError(ex.Message);
            }
            finally
            {
                if (!completed)
                {
                    compressor?.Dispose();
                    decompressor?.Dispose();
                }
            }

            return CreateArray([.. chunks]);
        }
    }

    // The message ports of the cross-realm transforms (https://streams.spec.whatwg.org/#cross-realm-transforms), held by
    // opaque objects of the realm: the ports are never exposed to the scripts
    private readonly ConditionalWeakTable<TValue, MessagePort> _crossRealmPorts = [];

    /// <summary>
    /// Creates the functions with which Streams.js uses the message ports of the transferred streams: createChannel()
    /// returns the handle of a new port and the transferred data of the port entangled with it (the transfer steps of the
    /// port, without the transfer list of the message: it is not a port of MessageEvent.ports), and receivePort() runs
    /// the transfer-receiving steps of the port in this realm.
    /// </summary>
    private TValue CreateCrossRealmHooks()
    {
        var adapter = Adapter;
        var hooks = CreateObject();
        SetMember(hooks, "createChannel", adapter.CreateFunction("createChannel", 0, (_, _) =>
        {
            var channel = new MessageChannel();
            channel.Port1.SetRelevantGlobalCore(GlobalScope);
            var transferred = CreateObject();
            Agent.SerializedPlatformObjects.AddOrUpdate(transferred, ((IStructuredTransferable)channel.Port2).Transfer());
            return CreateArray([CreatePortHandle(channel.Port1), transferred]);
        }));
        SetMember(hooks, "receivePort", adapter.CreateFunction("receivePort", 1, (_, args) =>
        {
            if (!Agent.SerializedPlatformObjects.TryGetValue(args[0], out var data) || data is not ITransferredData transferred || transferred.Receive(GlobalScope) is not MessagePort port)
                throw adapter.CreateException(ToJsError(new DomException("The stream could not be deserialized", "DataCloneError")));

            return CreatePortHandle(port);
        }));

        // https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessage: the serialization errors are thrown
        SetMember(hooks, "postMessage", adapter.CreateFunction("postMessage", 2, (_, args) =>
        {
            try
            {
                GetPort(args[0]).PostMessageCore(args[1], [], source: null);
            }
            catch (DomException ex)
            {
                throw adapter.CreateException(ToJsError(ex));
            }

            return adapter.Undefined;
        }));

        // Adds the handlers of the message and messageerror events, and enables the port message queue
        SetMember(hooks, "listen", adapter.CreateFunction("listen", 3, (_, args) =>
        {
            var port = GetPort(args[0]);
            var onMessage = args[1];
            var onMessageError = args[2];
            port.AddEventListener("message", e =>
            {
                var data = ((MessageEvent)e).Data;
                adapter.Call(onMessage, adapter.Undefined, [TryAsValue(data, out var value) ? value : ToJs(data)]);
            });
            port.AddEventListener("messageerror", _ => adapter.Call(onMessageError, adapter.Undefined, []));
            port.Start();
            return adapter.Undefined;
        }));
        SetMember(hooks, "disentangle", adapter.CreateFunction("disentangle", 1, (_, args) =>
        {
            GetPort(args[0]).Disentangle();
            return adapter.Undefined;
        }));
        SetMember(hooks, "dataCloneError", adapter.CreateFunction("dataCloneError", 1, (_, args) => ToJsError(new DomException(adapter.ToString(args[0]), "DataCloneError"))));
        return hooks;

        TValue CreatePortHandle(MessagePort port)
        {
            var handle = CreateObject();
            _crossRealmPorts.AddOrUpdate(handle, port);
            return handle;
        }

        MessagePort GetPort(TValue handle) => _crossRealmPorts.TryGetValue(handle, out var port) ? port : throw new InvalidOperationException("The value is not the handle of a message port");
    }

    /// <summary>Returns the functions of Streams.js used by the structured clone to transfer the streams.</summary>
    private TValue GetStreamTransferSupport() => Adapter.Get(GetStreams(), Key("transferSupport"));

    /// <summary>Whether <paramref name="value"/> is a ReadableStream (of any realm of the agent).</summary>
    internal bool IsReadableStream(TValue value)
    {
        // The streams are created by Streams.js, whose records are shared by the realms of the agent
        if (!Adapter.IsObject(value) || Agent.StreamInternals is null)
            return false;

        var getStream = Adapter.Get(Adapter.Get(GetStreams(), Key("fetchSupport")), Key("getStream"));
        return !Adapter.IsUndefined(Adapter.Call(getStream, Adapter.Undefined, [value]));
    }

    /// <summary>Converts a ReadableStream (see <see cref="IsReadableStream"/>) to the value given to the .NET members, which read its chunks through this realm.</summary>
    internal JsReadableStream ToJsReadableStream(TValue value)
    {
        var fetchSupport = Adapter.Get(GetStreams(), Key("fetchSupport"));
        var record = Adapter.Call(Adapter.Get(fetchSupport, Key("getStream")), Adapter.Undefined, [value]);
        return new JsReadableStream(new ReadableStreamSource(this, fetchSupport, record));
    }

    /// <summary>The operations of the .NET members on a ReadableStream of Streams.js (the record of the stream).</summary>
    private sealed class ReadableStreamSource(WebIdlRealm<TAdapter, TValue> realm, TValue fetchSupport, TValue record) : IJsReadableStreamSource
    {
        public bool IsLocked => CallBoolean("isLocked");

        public bool IsDisturbed => CallBoolean("isDisturbed");

        public Action ReadChunks(Action<byte[]> onChunk, Action onEnd, Action onError, Action onInvalidChunk)
        {
            var adapter = realm.Adapter;
            if (IsLocked)
                throw new TypeErrorException("The stream is locked");

            var chunk = adapter.CreateFunction("onChunk", 1, (_, args) =>
            {
                onChunk(realm.ToBufferSource(args[0], 1u << (int)JsBufferKind.Uint8Array, allowShared: true, "Uint8Array").ToArray());
                return adapter.Undefined;
            });
            var end = adapter.CreateFunction("onEnd", 0, (_, _) =>
            {
                onEnd();
                return adapter.Undefined;
            });
            var error = adapter.CreateFunction("onError", 1, (_, _) =>
            {
                onError();
                return adapter.Undefined;
            });
            var invalidChunk = adapter.CreateFunction("onInvalidChunk", 0, (_, _) =>
            {
                onInvalidChunk();
                return adapter.Undefined;
            });
            var reading = adapter.Call(adapter.Get(fetchSupport, realm.Key("readChunks")), adapter.Undefined, [record, chunk, end, error, invalidChunk]);
            var cancel = adapter.Get(reading, realm.Key("cancel"));
            return () => adapter.Call(cancel, adapter.Undefined, []);
        }

        private bool CallBoolean(string name) => realm.Adapter.ToBoolean(realm.Adapter.Call(realm.Adapter.Get(fetchSupport, realm.Key(name)), realm.Adapter.Undefined, [record]));
    }

    /// <summary>The kinds of the BufferSource type: all the buffer source types except SharedArrayBuffer.</summary>
    private const uint BufferSourceKinds = ((1u << ((int)JsBufferKind.Float64Array + 1)) - 1) & ~(1u << (int)JsBufferKind.SharedArrayBuffer);

    /// <summary>
    /// Defines the streaming HTML insertion methods proposed by https://github.com/whatwg/html/pull/12758 (e.g.
    /// <c>Element.prototype.streamAppendHTMLUnsafe()</c>): they return a WritableStream whose sink is the
    /// <see cref="HtmlStreamWriter"/> of the .NET method.
    /// </summary>
    private void DefineHtmlStreamingMethods(TValue prototype, string interfaceName)
    {
        switch (interfaceName)
        {
            case "Element":
                DefineContainerMethods(Generated.Binding_Element<TAdapter, TValue>.Binding,
                    (element, options) => ((Element)element).StreamHtml(options), (element, options) => ((Element)element).StreamHtmlUnsafe(options),
                    (element, options) => ((Element)element).StreamAppendHtml(options), (element, options) => ((Element)element).StreamAppendHtmlUnsafe(options),
                    (element, options) => ((Element)element).StreamPrependHtml(options), (element, options) => ((Element)element).StreamPrependHtmlUnsafe(options));
                DefineChildNodeMethods(Generated.Binding_Element<TAdapter, TValue>.Binding,
                    (element, options) => ((Element)element).StreamBeforeHtml(options), (element, options) => ((Element)element).StreamBeforeHtmlUnsafe(options),
                    (element, options) => ((Element)element).StreamAfterHtml(options), (element, options) => ((Element)element).StreamAfterHtmlUnsafe(options),
                    (element, options) => ((Element)element).StreamReplaceWithHtml(options), (element, options) => ((Element)element).StreamReplaceWithHtmlUnsafe(options));
                break;

            case "ShadowRoot":
                DefineContainerMethods(Generated.Binding_ShadowRoot<TAdapter, TValue>.Binding,
                    (root, options) => ((ShadowRoot)root).StreamHtml(options), (root, options) => ((ShadowRoot)root).StreamHtmlUnsafe(options),
                    (root, options) => ((ShadowRoot)root).StreamAppendHtml(options), (root, options) => ((ShadowRoot)root).StreamAppendHtmlUnsafe(options),
                    (root, options) => ((ShadowRoot)root).StreamPrependHtml(options), (root, options) => ((ShadowRoot)root).StreamPrependHtmlUnsafe(options));
                break;

            case "CharacterData":
                DefineChildNodeMethods(Generated.Binding_CharacterData<TAdapter, TValue>.Binding,
                    (node, options) => ((CharacterData)node).StreamBeforeHtml(options), (node, options) => ((CharacterData)node).StreamBeforeHtmlUnsafe(options),
                    (node, options) => ((CharacterData)node).StreamAfterHtml(options), (node, options) => ((CharacterData)node).StreamAfterHtmlUnsafe(options),
                    (node, options) => ((CharacterData)node).StreamReplaceWithHtml(options), (node, options) => ((CharacterData)node).StreamReplaceWithHtmlUnsafe(options));
                break;
        }

        void DefineContainerMethods(InterfaceBinding<TAdapter, TValue> binding, SafeMethod set, UnsafeMethod setUnsafe, SafeMethod append, UnsafeMethod appendUnsafe, SafeMethod prepend, UnsafeMethod prependUnsafe)
        {
            Define(binding, "streamHTML", set, ceReactions: true);
            Define(binding, "streamAppendHTML", append, ceReactions: false);
            Define(binding, "streamPrependHTML", prepend, ceReactions: false);
            Define(binding, "streamHTMLUnsafe", setUnsafe, ceReactions: true);
            Define(binding, "streamAppendHTMLUnsafe", appendUnsafe, ceReactions: false);
            Define(binding, "streamPrependHTMLUnsafe", prependUnsafe, ceReactions: false);
        }

        void DefineChildNodeMethods(InterfaceBinding<TAdapter, TValue> binding, SafeMethod before, UnsafeMethod beforeUnsafe, SafeMethod after, UnsafeMethod afterUnsafe, SafeMethod replaceWith, UnsafeMethod replaceWithUnsafe)
        {
            Define(binding, "streamBeforeHTML", before, ceReactions: false);
            Define(binding, "streamAfterHTML", after, ceReactions: false);
            Define(binding, "streamReplaceWithHTML", replaceWith, ceReactions: true);
            Define(binding, "streamBeforeHTMLUnsafe", beforeUnsafe, ceReactions: false);
            Define(binding, "streamAfterHTMLUnsafe", afterUnsafe, ceReactions: false);
            Define(binding, "streamReplaceWithHTMLUnsafe", replaceWithUnsafe, ceReactions: true);
        }

        void Define(InterfaceBinding<TAdapter, TValue> binding, string name, Delegate method, bool ceReactions)
        {
            DefineOperation(prototype, name, 0, (realm, thisValue, arguments) =>
            {
                var target = realm.This(thisValue, binding);
                var options = arguments.Length > 0 ? arguments[0] : realm.Adapter.Undefined;
                var writer = method switch
                {
                    SafeMethod safe => safe(target, Generated.WebIdlHelpers<TAdapter, TValue>.ToDictionary_Dom_SetHtmlOptions(realm, options)),
                    UnsafeMethod unsafeMethod => unsafeMethod(target, ToSetHtmlUnsafeOptionsOrTrustedHtmlParserOptions(realm, options)),
                    _ => throw new InvalidOperationException("Unexpected method"),
                };

                // The stream is created in the relevant realm of this (https://whatpr.org/html/12758/dynamic-markup-insertion.html#stream-html),
                // so are the DOMExceptions with which its writes are rejected
                return realm.GetRelevantRealm(thisValue).CreateHtmlWritableStream(writer);
            }, ceReactions);
        }
    }

    private delegate HtmlStreamWriter SafeMethod(object target, SetHtmlOptions options);

    private delegate HtmlStreamWriter UnsafeMethod(object target, SetHtmlUnsafeOptionsOrTrustedHtmlParserOptions options);

    /// <summary>Converts the options of an unsafe streaming method to the (SetHTMLUnsafeOptions or TrustedHTMLParserOptions) union.</summary>
    private static SetHtmlUnsafeOptionsOrTrustedHtmlParserOptions ToSetHtmlUnsafeOptionsOrTrustedHtmlParserOptions(WebIdlRealm<TAdapter, TValue> realm, TValue options)
    {
        if (realm.Adapter.IsObject(options) && realm.Unwrap(options) is TrustedHtmlParserOptions trustedOptions)
            return trustedOptions;

        return Generated.WebIdlHelpers<TAdapter, TValue>.ToDictionary_Dom_SetHtmlUnsafeOptions(realm, options);
    }

    /// <summary>Creates the WritableStream whose sink is <paramref name="writer"/> (createHtmlWritableStream of Streams.js).</summary>
    private TValue CreateHtmlWritableStream(HtmlStreamWriter writer)
    {
        var adapter = Adapter;
        var sink = CreateObject();
        SetMember(sink, "write", adapter.CreateFunction("write", 1, (_, args) =>
        {
            var chunk = adapter.ToString(args[0]);
            return Invoke(() => writer.Write(chunk));
        }));
        SetMember(sink, "close", adapter.CreateFunction("close", 0, (_, _) =>
        {
            Task? closed = null;
            Invoke(() => closed = writer.CloseAsync());
            return ToPromise(closed!);
        }));
        SetMember(sink, "abort", adapter.CreateFunction("abort", 0, (_, _) => Invoke(writer.Abort)));
        SetMember(sink, "setErrorStream", adapter.CreateFunction("setErrorStream", 1, (_, args) =>
        {
            var errorStream = args[0];
            writer.ErrorStream = error => adapter.RunInRealm(EngineRealm, () => adapter.Call(errorStream, adapter.Undefined, [ToJsError(error)]));
            return adapter.Undefined;
        }));
        return adapter.Call(adapter.Get(GetStreams(), Key("createHtmlWritableStream")), adapter.Undefined, [sink]);

        // The scripts and the custom element reactions run by the parser may throw: the errors of the parser are DOMExceptions
        TValue Invoke(Action action)
        {
            var previousDocument = Document.CurrentGlobalDocumentOrNull;
            Document.CurrentGlobalDocument = GlobalScope.EnvironmentDocument;
            try
            {
                action();
                return adapter.Undefined;
            }
            catch (Exception ex) when (!adapter.TryGetThrownValue(ex, out TValue? _))
            {
                throw ToJsException(ex);
            }
            finally
            {
                Document.CurrentGlobalDocumentOrNull = previousDocument;
            }
        }
    }

    // The streams of the scripts of the platform streams converted in this realm (the same object for each conversion). The
    // values are typed object: a ConditionalWeakTable<object, TValue> requires a TValue with a public parameterless
    // constructor for the trimming (IL2091), which the values of the engines do not have
    private readonly ConditionalWeakTable<object, object> _platformStreams = [];

    /// <summary>
    /// Returns the stream of the scripts of a <see cref="PlatformReadableStream"/> or a <see cref="PlatformWritableStream"/>
    /// (createPlatformReadableStream and createPlatformWritableStream of Streams.js), created in this realm when it is first
    /// converted.
    /// </summary>
    private TValue GetPlatformStream(object stream)
    {
        if (_platformStreams.TryGetValue(stream, out var existing))
            return (TValue)existing;

        return Adapter.RunInRealm(EngineRealm, () =>
        {
            var adapter = Adapter;
            var hooks = CreateObject();
            TValue created;
            if (stream is PlatformReadableStream readable)
            {
                SetMember(hooks, "pull", adapter.CreateFunction("pull", 0, (_, _) => InvokeAsync(readable.Pull)));
                SetMember(hooks, "cancel", adapter.CreateFunction("cancel", 1, (_, args) =>
                {
                    var reason = args.Length > 0 ? ToAny(args[0]) : null;
                    return InvokeAsync(() => readable.Cancel(reason));
                }));
                created = adapter.Call(adapter.Get(GetStreams(), Key("createPlatformReadableStream")), adapter.Undefined, [hooks, adapter.FromNumber(0), adapter.FromBoolean(readable.IsBytes)]);
            }
            else
            {
                var writable = (PlatformWritableStream)stream;
                SetMember(hooks, "write", adapter.CreateFunction("write", 1, (_, args) =>
                {
                    var chunk = ToPlatformChunk(args.Length > 0 ? args[0] : adapter.Undefined);
                    return InvokeAsync(() => writable.Write(chunk));
                }));
                SetMember(hooks, "close", adapter.CreateFunction("close", 0, (_, _) => InvokeAsync(writable.CloseAlgorithm)));
                SetMember(hooks, "abort", adapter.CreateFunction("abort", 1, (_, args) =>
                {
                    var reason = args.Length > 0 ? ToAny(args[0]) : null;
                    return InvokeAsync(() => writable.Abort(reason));
                }));
                created = adapter.Call(adapter.Get(GetStreams(), Key("createPlatformWritableStream")), adapter.Undefined, [hooks, adapter.FromNumber(1)]);
            }

            var result = adapter.Get(created, Key("stream"));
            _platformStreams.AddOrUpdate(stream, result);
            var controller = new PlatformStreamController(this, adapter.Get(created, Key("controller")));
            if (stream is PlatformReadableStream readableStream)
            {
                readableStream.Attach(controller);
            }
            else
            {
                ((PlatformWritableStream)stream).Attach(controller);
            }

            return result;
        });

        // An algorithm that may complete asynchronously: its task is a promise of the scripts (the exceptions of the library
        // are the errors of the scripts)
        TValue InvokeAsync(Func<Task> action)
        {
            Task task;
            try
            {
                task = action();
            }
            catch (Exception ex) when (!Adapter.TryGetThrownValue(ex, out TValue? _))
            {
                throw ToJsException(ex);
            }

            return task.IsCompletedSuccessfully ? Adapter.Undefined : ToPromise(task);
        }

        // A chunk written to a platform stream: the platform object, or the value of another type
        object? ToPlatformChunk(TValue value) => Adapter.IsObject(value) && Unwrap(value) is { } platformObject ? platformObject : ToAny(value);
    }

    /// <summary>The functions of Streams.js that control the stream of a platform stream.</summary>
    private sealed class PlatformStreamController(WebIdlRealm<TAdapter, TValue> realm, TValue controller) : IPlatformStreamController
    {
        public void Enqueue(object chunk) => Call("enqueue", () => realm.ToJs(chunk));

        public void Close() => Call("close", () => realm.Adapter.Undefined);

        public void Error(Exception error) => Call("error", () => realm.ToJsError(error));

        // controller.cancel() of a readable stream, controller.abort() of a writable stream (createPlatformReadableStream
        // and createPlatformWritableStream of Streams.js)
        public Task CancelOrAbort(object? reason)
        {
            var adapter = realm.Adapter;
            return adapter.RunInRealm(realm.EngineRealm, () =>
            {
                var function = adapter.Get(controller, realm.Key("cancel"));
                if (adapter.IsUndefined(function))
                {
                    function = adapter.Get(controller, realm.Key("abort"));
                }

                return realm.ToTask(adapter.Call(function, adapter.Undefined, [reason is null ? adapter.Undefined : realm.ToJs(reason)]));
            });
        }

        private void Call(string name, Func<TValue> argument)
        {
            var adapter = realm.Adapter;
            adapter.RunInRealm(realm.EngineRealm, () => adapter.Call(adapter.Get(controller, realm.Key(name)), adapter.Undefined, [argument()]));
        }
    }

    /// <summary>Defines Blob.prototype.stream() and Blob.prototype.textStream() (https://w3c.github.io/FileAPI/#blob-section).</summary>
    private void DefineBlobStreamMethods(TValue prototype)
    {
        var adapter = Adapter;
        foreach (var (name, factory) in (ReadOnlySpan<(string, string)>)[("stream", "createBlobStream"), ("textStream", "createBlobTextStream")])
        {
            var factoryName = factory;
            var operationName = name;
            var function = adapter.CreateFunction(operationName, 0, (thisValue, _) =>
            {
                if (Unwrap(adapter.IsUndefined(thisValue) || adapter.IsNull(thisValue) ? Global : thisValue) is not Blob blob)
                    throw CreateTypeError("Illegal invocation: 'this' does not implement interface Blob");

                var bytes = FromBuffer(JsBufferKind.Uint8Array, blob.Data);
                return adapter.Call(adapter.Get(GetStreams(), Key(factoryName)), adapter.Undefined, [bytes]);
            });
            DefineMethod(prototype, Key(operationName), function, enumerable: true);
        }
    }
}
