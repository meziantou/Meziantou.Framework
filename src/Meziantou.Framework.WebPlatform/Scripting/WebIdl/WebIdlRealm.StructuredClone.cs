using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The structured serialization of the JavaScript values (https://html.spec.whatwg.org/multipage/structured-data.html),
// implemented in JavaScript with the primitives of the engine. The serialized form is a tree of records (plain objects of
// the realm that serialized the value), which the realm of a destination deserializes as new objects of its own.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    // The internal slots are read with the intrinsic functions of the realm (Intrinsics.js), read when the realm is created
    // (before the user code can replace them). The records: { t: type, v: value, ... }.
    private const string StructuredCloneScript = """
        (function (intrinsics, kinds, classify, isLengthTracking, platformSerialize, platformDeserialize, platformCanTransfer, platformTransfer, dataCloneError, crossOriginIsolated, scriptPlatformObjects, fetchPlatformObjects, observablePlatformObjects, cryptoPlatformObjects, platformDeserializeCryptoKey, setErrorStack, SharedArrayBuffer_, platformShareBuffer, platformReceiveBuffer, platformStreams) {
          'use strict';
          // The intrinsics of the realm (Intrinsics.js), read when the realm was created: this script is evaluated on first
          // use, after the page may have replaced the functions of the global object (e.g. WeakMap.prototype.get, which would
          // receive the maps of the internal slots, or Map.prototype.set and the array iterator, which would receive the
          // records, such as the key material of a CryptoKey). The loops do not use the iterators, and the property
          // descriptors have no prototype (a getter of Object.prototype would read them).
          const {
            apply, getOwnPropertyDescriptor, getPrototypeOf, defineProperty, ownKeys, ObjectCreate: objectCreate, ObjectKeys: keys, hasOwn,
            booleanValueOf, numberValueOf, stringValueOf, bigIntValueOf, dateGetTime, regExpSource, regExpFlagGetters,
            arrayBufferByteLength, arrayBufferResizable, arrayBufferMaxByteLength, arrayBufferDetached, arrayBufferTransfer,
            typedArrayName, typedArrayBuffer, typedArrayByteOffset, typedArrayLength, typedArrayKeys, typedArraySet, typedArrayConstructors,
            dataViewBuffer, dataViewByteOffset, dataViewByteLength, Map_, mapEntries, mapSet, mapGet, mapHas, mapIteratorNext,
            setValues, setAdd, setIteratorNext, weakMapGet, errorStackGetter, String_, Uint8Array_, ArrayBuffer_,
          } = intrinsics;
          const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
          const typeErrorPrototype = intrinsics.TypeError_.prototype;
          // The global object has no SharedArrayBuffer property when the agent cluster is not cross-origin isolated: the
          // intrinsic constructor is given by the host
          const sharedArrayBufferByteLength = typeof SharedArrayBuffer_ === 'function' ? getter(SharedArrayBuffer_.prototype, 'byteLength') : null;
          const sharedArrayBufferGrowable = typeof SharedArrayBuffer_ === 'function' ? getter(SharedArrayBuffer_.prototype, 'growable') ?? null : null;
          const sharedArrayBufferMaxByteLength = typeof SharedArrayBuffer_ === 'function' ? getter(SharedArrayBuffer_.prototype, 'maxByteLength') ?? null : null;
          // The items and the fields are defined as data properties: the setters of the prototypes (e.g. a setter of
          // Object.prototype for an index) are not called
          const append = (array, item) => { defineProperty(array, array.length, { __proto__: null, value: item, writable: true, enumerable: true, configurable: true }); };
          const dataProperty = (value, enumerable) => ({ __proto__: null, value, writable: true, enumerable, configurable: true });
          const errorConstructors = { __proto__: null, Error: intrinsics.Error_, EvalError: intrinsics.EvalError_, RangeError: intrinsics.RangeError_, ReferenceError: intrinsics.ReferenceError_, SyntaxError: intrinsics.SyntaxError_, TypeError: intrinsics.TypeError_, URIError: intrinsics.URIError_ };
          const constructors = {
            __proto__: null, Boolean: intrinsics.Boolean_, Number: intrinsics.Number_, String: String_, Date: intrinsics.Date_, RegExp: intrinsics.RegExp_, ArrayBuffer: ArrayBuffer_,
            DataView: intrinsics.DataView_, Map: Map_, Set: intrinsics.Set_, Array: intrinsics.Array_, Object: intrinsics.Object_, Uint8Array: Uint8Array_,
          };
          const typedArrayNames = ownKeys(typedArrayConstructors);
          for (let i = 0; i < typedArrayNames.length; i++) constructors[typedArrayNames[i]] = typedArrayConstructors[typedArrayNames[i]];

          // Calls an intrinsic function of a view that throws a TypeError when the view is out of bounds or detached. The
          // other exceptions are not caught: a RangeError tells that the call stack is full, not that the view is invalid.
          const callOnView = (f, view, message) => {
            try { return apply(f, view, []); }
            catch (error) {
              if (getPrototypeOf(error) === typeErrorPrototype) throw dataCloneError(message);
              throw error;
            }
          };

          // A copy of the bytes of a buffer (ArrayBuffer.prototype.slice would create the object with the species constructor
          // of the page)
          const copyBuffer = (target, source) => { apply(typedArraySet, new Uint8Array_(target), [new Uint8Array_(source)]); return target; };

          // The kind of a platform object implemented in JavaScript (Streams.js: the streams, their readers and controllers...;
          // Fetch.js: Request and Response; Observable.js), which is not serializable (the streams are only transferable)
          const scriptObjectKind = (value) => {
            const record = apply(weakMapGet, scriptPlatformObjects, [value]) ?? apply(weakMapGet, fetchPlatformObjects, [value]);
            if (record !== undefined) return record.kind;
            return apply(weakMapGet, observablePlatformObjects, [value]) !== undefined ? 'Observable' : undefined;
          };

          // The values are visited without recursion, in the order of the specification (depth first): the depth of a value is
          // not limited by the call stack, and a full call stack throws before a part of the value is lost. A frame holds the
          // values of a record that remain to serialize; the frames are a list, the innermost first (context.top).
          const pushFrame = (context, kind, record, source, items, count) => {
            context.top = { __proto__: null, parent: context.top, kind, record, source, items, count, index: 0 };
          };
          const frameKinds = { __proto__: null, properties: 0, entries: 1, values: 2, cause: 3 };

          // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal
          function serialize(root, memory, forStorage) {
            const context = { __proto__: null, memory, forStorage, top: null };
            const result = visit(root, context);
            for (let frame = context.top; frame !== null; frame = context.top) {
              const index = frame.index++;
              if (index === frame.count) {
                // The innermost frame is this one: the frames pushed for its values are done
                context.top = frame.parent;
                continue;
              }

              const record = frame.record;
              switch (frame.kind) {
                case frameKinds.properties: {
                  const key = frame.items[index];
                  if (apply(hasOwn, frame.source, [key])) append(record.p, [key, visit(frame.source[key], context)]);
                  break;
                }
                // The key then the value of each entry
                case frameKinds.entries: {
                  const item = visit(frame.items[index >> 1][index & 1], context);
                  if ((index & 1) === 0) append(record.entries, [item, undefined]);
                  else record.entries[index >> 1][1] = item;
                  break;
                }
                case frameKinds.values: append(record.values, visit(frame.items[index], context)); break;
                case frameKinds.cause: record.cause = visit(frame.source, context); break;
              }
            }

            return result;
          }

          // Creates the record of a value; the values that it contains are serialized later by the frame it pushes
          function visit(value, context) {
            const { memory, forStorage } = context;
            const type = typeof value;
            if (type === 'symbol') throw dataCloneError('A symbol could not be cloned');
            if ((type !== 'object' && type !== 'function') || value === null) return { t: 'primitive', v: value };
            const existing = apply(mapGet, memory, [value]);
            if (existing !== undefined) return existing;
            const record = objectCreate(null);
            apply(mapSet, memory, [value, record]);
            let result;
            const kind = classify(value);
            switch (kind) {
              case kinds.boolean: record.t = 'Boolean'; record.v = apply(booleanValueOf, value, []); break;
              case kinds.number: record.t = 'Number'; record.v = apply(numberValueOf, value, []); break;
              case kinds.bigInt: record.t = 'BigInt'; record.v = apply(bigIntValueOf, value, []); break;
              case kinds.string: record.t = 'String'; record.v = apply(stringValueOf, value, []); break;
              case kinds.symbol: throw dataCloneError('A Symbol object could not be cloned');
              case kinds.date: record.t = 'Date'; record.v = apply(dateGetTime, value, []); break;
              case kinds.regExp: {
                // [[OriginalSource]] and [[OriginalFlags]] (RegExp.prototype.flags reads the properties of the object)
                let flags = '';
                for (let i = 0; i < regExpFlagGetters.length; i++) if (apply(regExpFlagGetters[i].getter, value, [])) flags += regExpFlagGetters[i].flag;
                record.t = 'RegExp'; record.source = apply(regExpSource, value, []); record.flags = flags;
                break;
              }
              case kinds.arrayBuffer: {
                if (apply(arrayBufferDetached, value, [])) throw dataCloneError('A detached ArrayBuffer could not be cloned');
                record.t = 'ArrayBuffer'; record.v = copyBuffer(new ArrayBuffer_(apply(arrayBufferByteLength, value, [])), value);
                if (apply(arrayBufferResizable, value, [])) record.maxByteLength = apply(arrayBufferMaxByteLength, value, []);
                break;
              }
              case kinds.sharedArrayBuffer:
                // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal: a SharedArrayBuffer
                // can only be serialized when the current settings object is cross-origin isolated
                if (!crossOriginIsolated) throw dataCloneError('A SharedArrayBuffer could not be cloned: the document is not cross-origin isolated');
                if (forStorage) throw dataCloneError('A SharedArrayBuffer could not be stored');
                // The data block is shared (with the agent cluster of the realm), the length is the current one
                record.t = 'SharedArrayBuffer'; record.v = platformShareBuffer(value); record.byteLength = apply(sharedArrayBufferByteLength, value, []);
                if (sharedArrayBufferGrowable !== null && apply(sharedArrayBufferGrowable, value, [])) record.maxByteLength = apply(sharedArrayBufferMaxByteLength, value, []);
                break;
              case kinds.typedArray:
                // An out of bounds view (its buffer was shrunk) throws
                callOnView(typedArrayKeys, value, 'An out of bounds or detached typed array could not be cloned');
                record.t = 'TypedArray'; record.name = apply(typedArrayName, value, []);
                record.buffer = visit(apply(typedArrayBuffer, value, []), context);
                record.byteOffset = apply(typedArrayByteOffset, value, []);
                record.length = isLengthTracking(value) ? undefined : apply(typedArrayLength, value, []);
                break;
              case kinds.dataView: {
                const byteLength = callOnView(dataViewByteLength, value, 'An out of bounds or detached DataView could not be cloned');
                record.t = 'DataView'; record.buffer = visit(apply(dataViewBuffer, value, []), context);
                record.byteOffset = apply(dataViewByteOffset, value, []);
                record.byteLength = isLengthTracking(value) ? undefined : byteLength;
                break;
              }
              case kinds.map: {
                record.t = 'Map'; record.entries = [];
                // The entries are read before they are serialized (the serialization of a value can change the map)
                const entries = [];
                const iterator = apply(mapEntries, value, []);
                for (let step = apply(mapIteratorNext, iterator, []); !step.done; step = apply(mapIteratorNext, iterator, [])) append(entries, step.value);
                pushFrame(context, frameKinds.entries, record, undefined, entries, entries.length * 2);
                break;
              }
              case kinds.set: {
                record.t = 'Set'; record.values = [];
                const values = [];
                const iterator = apply(setValues, value, []);
                for (let step = apply(setIteratorNext, iterator, []); !step.done; step = apply(setIteratorNext, iterator, [])) append(values, step.value);
                pushFrame(context, frameKinds.values, record, undefined, values, values.length);
                break;
              }
              case kinds.error: {
                record.t = 'Error';
                const name = value.name;
                record.name = typeof name === 'string' && apply(hasOwn, errorConstructors, [name]) ? name : 'Error';
                const message = getOwnPropertyDescriptor(value, 'message');
                if (message !== undefined && apply(hasOwn, message, ['value'])) record.message = `${message.value}`;
                // The stack trace ([[Stack]] of https://tc39.es/proposal-error-stack-accessor/): an own data property (e.g. a
                // stack set by the engine or by the code), else the Error.prototype.stack accessor
                const stack = getOwnPropertyDescriptor(value, 'stack');
                if (stack !== undefined) { if (apply(hasOwn, stack, ['value']) && typeof stack.value === 'string') record.stack = stack.value; }
                else if (errorStackGetter !== null && typeof (result = apply(errorStackGetter, value, [])) === 'string') record.stack = result;
                if (apply(hasOwn, value, ['cause'])) pushFrame(context, frameKinds.cause, record, value.cause, undefined, 1);
                break;
              }
              case kinds.platform:
                record.t = 'Platform'; record.v = platformSerialize(value, forStorage);
                // A platform object with an [[ErrorData]] internal slot (a DOMException) keeps its stack trace: the
                // Error.prototype.stack getter returns a string only for such objects
                if (errorStackGetter !== null && typeof (result = apply(errorStackGetter, value, [])) === 'string') {
                  const stack = getOwnPropertyDescriptor(value, 'stack');
                  if (stack === undefined) record.stack = result;
                  else if (apply(hasOwn, stack, ['value']) && typeof stack.value === 'string') record.stack = stack.value;
                }
                break;
              case kinds.array:
              case kinds.ordinary: {
                if (kind === kinds.array) { record.t = 'Array'; record.length = value.length; }
                else {
                  // The CryptoKey objects (WebCrypto.js) are serializable (https://w3c.github.io/webcrypto/#cryptokey-interface-serialization)
                  if ((result = apply(weakMapGet, cryptoPlatformObjects, [value])) !== undefined) {
                    if (result.kind !== 'CryptoKey') throw dataCloneError(`The ${result.kind} object could not be cloned`);
                    record.t = 'CryptoKey'; record.v = result.realm.serializeKey(result);
                    break;
                  }

                  if ((result = scriptObjectKind(value)) !== undefined) throw dataCloneError(`The ${result} object could not be cloned`);
                  record.t = 'Object';
                }

                record.p = [];
                const propertyKeys = keys(value);
                pushFrame(context, frameKinds.properties, record, value, propertyKeys, propertyKeys.length);
                break;
              }
              // "Otherwise, if value has any internal slot other than [[Prototype]], [[Extensible]], or [[PrivateElements]]"
              // (e.g. a promise, a generator) and "if value is an exotic object" (e.g. a proxy)
              default: throw dataCloneError(type === 'function' ? 'A function could not be cloned' : 'The object could not be cloned');
            }

            return record;
          }

          // https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize: no code of the page runs, so the
          // containers are filled in any order, without recursion
          function deserialize(root) {
            const context = { __proto__: null, memory: new Map_(), top: null };
            const result = create(root, context);
            for (let frame = context.top; frame !== null; frame = context.top) {
              context.top = frame.parent;
              const { record, source: value } = frame;
              switch (frame.kind) {
                case frameKinds.properties:
                  for (let i = 0; i < record.p.length; i++) defineProperty(value, record.p[i][0], dataProperty(create(record.p[i][1], context), true));
                  break;
                case frameKinds.entries:
                  for (let i = 0; i < record.entries.length; i++) apply(mapSet, value, [create(record.entries[i][0], context), create(record.entries[i][1], context)]);
                  break;
                case frameKinds.values:
                  for (let i = 0; i < record.values.length; i++) apply(setAdd, value, [create(record.values[i], context)]);
                  break;
                case frameKinds.cause: defineProperty(value, 'cause', dataProperty(create(record.cause, context), false)); break;
              }
            }

            return result;
          }

          // Creates the value of a record; the values that it contains are created later by the frame it pushes
          function create(record, context) {
            if (record.t === 'primitive') return record.v;
            const { memory } = context;
            if (apply(mapHas, memory, [record])) return apply(mapGet, memory, [record]);
            let value;
            switch (record.t) {
              case 'Boolean': value = new constructors.Boolean(record.v); break;
              case 'Number': value = new constructors.Number(record.v); break;
              case 'BigInt': value = constructors.Object(record.v); break;
              case 'String': value = new constructors.String(record.v); break;
              case 'Date': value = new constructors.Date(record.v); break;
              case 'RegExp': value = new constructors.RegExp(record.source, record.flags); break;
              case 'ArrayBuffer': {
                const byteLength = apply(arrayBufferByteLength, record.v, []);
                value = copyBuffer('maxByteLength' in record ? new ArrayBuffer_(byteLength, { maxByteLength: record.maxByteLength }) : new ArrayBuffer_(byteLength), record.v);
                break;
              }
              // A new SharedArrayBuffer object of the realm, which shares the data block (it throws in another agent cluster)
              case 'SharedArrayBuffer': value = platformReceiveBuffer(record.v, record.byteLength, record.maxByteLength); break;
              case 'TypedArray': value = new constructors[record.name](create(record.buffer, context), record.byteOffset, record.length); break;
              case 'DataView': value = new constructors.DataView(create(record.buffer, context), record.byteOffset, record.byteLength); break;
              case 'Map': value = new constructors.Map(); pushFrame(context, frameKinds.entries, record, value); break;
              case 'Set': value = new constructors.Set(); pushFrame(context, frameKinds.values, record, value); break;
              case 'Error':
                value = new errorConstructors[record.name]();
                if ('message' in record) defineProperty(value, 'message', dataProperty(record.message, false));
                // The engines without a [[Stack]] internal slot have a stack own property
                if ('stack' in record && !setErrorStack(value, record.stack)) defineProperty(value, 'stack', dataProperty(record.stack, false));
                if ('cause' in record) pushFrame(context, frameKinds.cause, record, value);
                break;
              case 'Array': value = new constructors.Array(record.length); pushFrame(context, frameKinds.properties, record, value); break;
              case 'Object': value = new constructors.Object(); pushFrame(context, frameKinds.properties, record, value); break;
              case 'Platform':
                value = platformDeserialize(record.v);
                if ('stack' in record && !setErrorStack(value, record.stack)) defineProperty(value, 'stack', dataProperty(record.stack, false));
                break;
              case 'CryptoKey': value = platformDeserializeCryptoKey(record.v); break;
              // The transfer-receiving steps of a stream (https://streams.spec.whatwg.org/#transferrable-streams)
              case 'Stream': value = platformStreams().receive(record.kind, record.v); break;
            }

            apply(mapSet, memory, [record, value]);
            return value;
          }

          // The streams (Streams.js) are transferable: ReadableStream, WritableStream and TransformStream
          const isTransferableStream = (value) => {
            const record = apply(weakMapGet, scriptPlatformObjects, [value]);
            return record !== undefined && (record.kind === 'ReadableStream' || record.kind === 'WritableStream' || record.kind === 'TransformStream') && platformStreams().isTransferable(value);
          };

          // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializewithtransfer: the ArrayBuffer
          // objects and the transferable platform objects (e.g. MessagePort, ReadableStream)
          function serializeWithTransfer(value, transferList, forStorage) {
            const memory = new Map_();
            const buffers = [];
            const platformObjects = [];
            const streams = [];
            for (let i = 0; i < transferList.length; i++) {
              const transferable = transferList[i];
              if (apply(mapHas, memory, [transferable])) throw dataCloneError('An object could not be transferred twice');
              if (classify(transferable) === kinds.arrayBuffer) {
                const record = objectCreate(null);
                record.t = 'ArrayBuffer';
                apply(mapSet, memory, [transferable, record]);
                append(buffers, transferable);
              } else if (isTransferableStream(transferable)) {
                const record = objectCreate(null);
                record.t = 'Stream';
                record.kind = apply(weakMapGet, scriptPlatformObjects, [transferable]).kind;
                apply(mapSet, memory, [transferable, record]);
                append(streams, transferable);
              } else if (platformCanTransfer(transferable, false)) {
                const record = objectCreate(null);
                record.t = 'Platform';
                apply(mapSet, memory, [transferable, record]);
                append(platformObjects, transferable);
              } else {
                throw dataCloneError('The object could not be transferred');
              }
            }

            const serialized = serialize(value, memory, forStorage);
            for (let i = 0; i < buffers.length; i++) {
              if (apply(arrayBufferDetached, buffers[i], [])) throw dataCloneError('A detached ArrayBuffer could not be transferred');
            }

            // The platform objects are checked after the serialization too (e.g. a detached MessagePort)
            for (let i = 0; i < platformObjects.length; i++) platformCanTransfer(platformObjects[i], true);

            // A locked stream cannot be transferred (the transfer steps of the streams): it is checked before any object is
            // transferred
            for (let i = 0; i < streams.length; i++) platformStreams().validate(streams[i]);

            for (let i = 0; i < buffers.length; i++) {
              const transferable = buffers[i];
              // The transferred buffer keeps the data, and the maximum length of a resizable buffer; the transferable is detached
              const record = apply(mapGet, memory, [transferable]);
              if (apply(arrayBufferResizable, transferable, [])) record.maxByteLength = apply(arrayBufferMaxByteLength, transferable, []);
              record.v = apply(arrayBufferTransfer, transferable, []);
            }

            // The transfer steps of the platform objects (e.g. a MessagePort is detached)
            for (let i = 0; i < platformObjects.length; i++) apply(mapGet, memory, [platformObjects[i]]).v = platformTransfer(platformObjects[i]);

            // The transfer steps of the streams: the stream is piped through a message port, whose other side is received
            for (let i = 0; i < streams.length; i++) apply(mapGet, memory, [streams[i]]).v = platformStreams().transfer(streams[i]);
            return serialized;
          }

          return {
            // forStorage: https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeforstorage (e.g. the
            // state of the history entries)
            serialize: (value, transferList, forStorage) => transferList.length === 0 ? serialize(value, new Map_(), forStorage) : serializeWithTransfer(value, transferList, forStorage),
            deserialize,
          };
        })
        """;

    private (TValue Serialize, TValue Deserialize)? _structuredClone;

    /// <summary>
    /// StructuredSerialize (https://html.spec.whatwg.org/multipage/structured-data.html#structuredserialize) in this realm:
    /// <paramref name="value"/> is a value of the engine, a .NET platform object, or null for <c>undefined</c>. Throws a
    /// <c>DataCloneError</c> when the value cannot be serialized. The objects of <paramref name="transferList"/> (values of
    /// the engine) are transferred (https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializewithtransfer):
    /// the <c>ArrayBuffer</c> objects, the streams and the transferable platform objects (e.g. <c>MessagePort</c>).
    /// </summary>
    internal object StructuredSerialize(object? value, IReadOnlyList<object>? transferList = null, bool forStorage = false)
    {
        var jsValue = value switch
        {
            null => Adapter.Undefined,
            TValue v when Adapter.IsValue(v) && WebIdlBindings<TAdapter, TValue>.GetInterface(v.GetType()) is null => v,
            _ => ToJs(value),
        };

        if (transferList is null or { Count: 0 } && TrySerializeCommonValue(jsValue, out var commonValue))
            return new AgentSerializedValue(commonValue);

        var transfer = new TValue[transferList?.Count ?? 0];
        for (var i = 0; i < transfer.Length; i++)
        {
            transfer[i] = TryAsValue(transferList![i], out var v) ? v : ToJs(transferList[i]);
        }

        var (serialize, _) = GetStructuredCloneHelper();
        using var scope = StructuredClone.EnterSerialization();
        return new SerializedRecord(Adapter.RunInRealm(EngineRealm, () => Adapter.Call(serialize, Adapter.Undefined, [jsValue, Adapter.CreateArray(transfer), Adapter.FromBoolean(forStorage)])));
    }

    /// <summary>StructuredDeserialize (https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize) in this realm.</summary>
    internal TValue StructuredDeserialize(object? serialized)
    {
        if (serialized is AgentSerializedValue { Root: var root } && SerializedCommonObject.IsCommonValue(root))
            return DeserializeCommonValue(root);

        TValue record;
        if (serialized is SerializedRecord serializedRecord)
        {
            record = serializedRecord.Value;
        }
        else if (serialized is AgentSerializedValue agentValue)
        {
            // A value serialized by another agent: its records are created in this realm
            record = Adapter.RunInRealm(EngineRealm, () => ImportRecord(agentValue.Root));
        }
        else
        {
            return ToJs(StructuredClone.Deserialize(serialized));
        }

        var (_, deserialize) = GetStructuredCloneHelper();
        return Adapter.RunInRealm(EngineRealm, () => Adapter.Call(deserialize, Adapter.Undefined, [record]));
    }

    /// <summary>
    /// StructuredSerializeWithTransfer in this realm for another agent (e.g. a message posted to a worker): the records of
    /// the serialized value are converted to .NET values (<see cref="AgentSerializedValue"/>), which another engine
    /// instance can deserialize on another thread. With <paramref name="forStorage"/>, it is StructuredSerializeForStorage
    /// (https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeforstorage), e.g. an IndexedDB value.
    /// </summary>
    internal object StructuredSerializeForAgent(object? value, IReadOnlyList<object>? transferList = null, bool forStorage = false)
    {
        var serialized = StructuredSerialize(value, transferList, forStorage);
        return serialized is SerializedRecord record ? new AgentSerializedValue(ExportRecord(record.Value)) : serialized;
    }

    /// <summary>
    /// Converts a record to .NET values. The containers (the arrays and the records) are created empty, then filled in any order:
    /// a value nested deeply does not need a deep call stack.
    /// </summary>
    private object? ExportRecord(TValue root)
    {
        var adapter = Adapter;
        var memory = new Dictionary<TValue, object?>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(TValue Value, object Container)>();
        var result = Export(root);
        while (pending.TryPop(out var item))
        {
            var (value, container) = item;
            if (container is object?[] array)
            {
                for (var i = 0; i < array.Length; i++)
                {
                    array[i] = Export(adapter.Get(value, adapter.FromNumber(i)));
                }
            }
            else
            {
                var record = (ExportedRecord)container;
                foreach (var key in adapter.OwnKeys(value))
                {
                    if (adapter.IsString(key))
                    {
                        record.Fields.Add(new(adapter.AsString(key), Export(adapter.Get(value, key))));
                    }
                }
            }
        }

        return result;

        object? Export(TValue value)
        {
            if (adapter.IsUndefined(value))
                return UndefinedValue.Instance;

            if (adapter.IsNull(value))
                return null;

            if (adapter.IsBoolean(value))
                return adapter.AsBoolean(value);

            if (adapter.IsNumber(value))
                return adapter.AsNumber(value);

            if (adapter.IsString(value))
                return adapter.AsString(value);

            if (adapter.IsBigInt(value))
                return adapter.ToBigInt(value);

            if (!adapter.IsObject(value))
                throw new DomException("The value could not be cloned", "DataCloneError");

            if (memory.TryGetValue(value, out var existing))
                return existing;

            object exported;
            if (Agent.SerializedPlatformObjects.TryGetValue(value, out var platformObject))
            {
                exported = new ExportedPlatformObject(platformObject);
            }
            else if (adapter.TryGetBufferSource(value, out var kind, out var isShared, out var bytes))
            {
                // The memory of a SharedArrayBuffer cannot be shared with another engine
                if (isShared || kind != JsBufferKind.ArrayBuffer)
                    throw new DomException("A SharedArrayBuffer could not be sent to another agent", "DataCloneError");

                exported = bytes.ToArray();
            }
            else
            {
                exported = adapter.IsArray(value) ? new object?[(int)adapter.ToNumber(adapter.Get(value, Key("length")))] : new ExportedRecord();
                pending.Push((value, exported));
            }

            memory[value] = exported;
            return exported;
        }
    }

    /// <summary>Converts the .NET values of a record to the values of this realm, without recursion, as <see cref="ExportRecord"/>.</summary>
    private TValue ImportRecord(object? root)
    {
        var adapter = Adapter;
        var memory = new Dictionary<object, TValue>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(ExportedRecord Source, TValue Record)>();
        var result = Import(root, arrayDepth: 0);
        while (pending.TryPop(out var item))
        {
            foreach (var (key, field) in item.Source.Fields)
            {
                SetMember(item.Record, key, Import(field, arrayDepth: 0));
            }
        }

        return result;

        TValue Import(object? value, int arrayDepth)
        {
            switch (value)
            {
                case null:
                    return adapter.Null;
                case UndefinedValue:
                    return adapter.Undefined;
                case bool boolean:
                    return adapter.FromBoolean(boolean);
                case double number:
                    return adapter.FromNumber(number);
                case string text:
                    return adapter.FromString(text);
                case System.Numerics.BigInteger bigInt:
                    return adapter.FromBigInt(bigInt);
            }

            if (memory.TryGetValue(value, out var existing))
                return existing;

            TValue imported;
            switch (value)
            {
                case byte[] bytes:
                    imported = adapter.CreateArrayBuffer(bytes);
                    break;

                case object?[] items when arrayDepth < MaxImportedArrayDepth:
                    var values = new TValue[items.Length];
                    for (var i = 0; i < items.Length; i++)
                    {
                        values[i] = Import(items[i], arrayDepth + 1);
                    }

                    imported = adapter.CreateArray(values);
                    break;

                case ExportedPlatformObject platformObject:
                    imported = CreateInternalObject();
                    if (platformObject.Value is { } data)
                    {
                        Agent.SerializedPlatformObjects.AddOrUpdate(imported, data);
                    }

                    break;

                case ExportedRecord exportedRecord:
                    // The records have no prototype and their fields are data properties, as the records of this realm: the
                    // members of Object.prototype (e.g. a setter or a getter that the page defined) do not receive them
                    imported = adapter.CreateObject(adapter.Null);
                    pending.Push((exportedRecord, imported));
                    break;

                default:
                    throw new DomException("The value could not be deserialized", "DataCloneError");
            }

            memory[value] = imported;
            return imported;
        }
    }

    /// <summary>
    /// The number of arrays nested in each other without a record between them that a stored value can have: the arrays are the
    /// fields of the records and their items (e.g. the name and the value of a property), as each array of the page is in a record.
    /// </summary>
    private const int MaxImportedArrayDepth = 4;

    /// <summary>The kinds of the objects for the structured serialization (the <c>kinds</c> of the script).</summary>
    private enum StructuredCloneKind
    {
        /// <summary>An object that cannot be serialized: a function, an exotic object, or an object with another internal slot.</summary>
        Other,
        Ordinary,
        Array,
        Boolean,
        Number,
        BigInt,
        String,
        Symbol,
        Date,
        RegExp,
        ArrayBuffer,
        SharedArrayBuffer,
        TypedArray,
        DataView,
        Map,
        Set,
        Error,
        Platform,
    }

    /// <summary>The internal slots tested by StructuredSerializeInternal (https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal), in its order.</summary>
    private static readonly (JsInternalSlot Slot, StructuredCloneKind Kind)[] StructuredCloneSlots =
    [
        (JsInternalSlot.BooleanData, StructuredCloneKind.Boolean),
        (JsInternalSlot.NumberData, StructuredCloneKind.Number),
        (JsInternalSlot.BigIntData, StructuredCloneKind.BigInt),
        (JsInternalSlot.StringData, StructuredCloneKind.String),
        (JsInternalSlot.SymbolData, StructuredCloneKind.Symbol),
        (JsInternalSlot.DateValue, StructuredCloneKind.Date),
        (JsInternalSlot.RegExpMatcher, StructuredCloneKind.RegExp),
        (JsInternalSlot.ArrayBufferData, StructuredCloneKind.ArrayBuffer),
        (JsInternalSlot.SharedArrayBufferData, StructuredCloneKind.SharedArrayBuffer),
        (JsInternalSlot.TypedArrayName, StructuredCloneKind.TypedArray),
        (JsInternalSlot.DataView, StructuredCloneKind.DataView),
        (JsInternalSlot.MapData, StructuredCloneKind.Map),
        (JsInternalSlot.SetData, StructuredCloneKind.Set),
        (JsInternalSlot.ErrorData, StructuredCloneKind.Error),
    ];

    /// <summary>
    /// Returns the kind of a value for the structured serialization, without running code of the page: the kind depends on the
    /// internal slots of the object, not on properties that the page can define (e.g. <c>Symbol.toStringTag</c>).
    /// </summary>
    private StructuredCloneKind GetStructuredCloneKind(TValue value)
    {
        if (!Adapter.IsObject(value))
            return StructuredCloneKind.Other;

        // The platform objects first: a DOMException has an [[ErrorData]] internal slot
        if (Unwrap(value) is not null)
            return StructuredCloneKind.Platform;

        var isOrdinary = Adapter.IsOrdinaryObject(value);
        if (isOrdinary is true)
            return StructuredCloneKind.Ordinary;

        if (Adapter.IsArray(value))
            return StructuredCloneKind.Array;

        foreach (var (slot, kind) in StructuredCloneSlots)
        {
            if (Adapter.HasInternalSlot(value, slot) ?? throw new NotSupportedException($"The adapter of the engine must implement {nameof(IJsAdapter<TValue>.HasInternalSlot)} to serialize the objects"))
                return kind;
        }

        return isOrdinary is false || Adapter.IsCallable(value) ? StructuredCloneKind.Other : StructuredCloneKind.Ordinary;
    }

    private (TValue Serialize, TValue Deserialize) GetStructuredCloneHelper()
    {
        if (_structuredClone is { } helper)
            return helper;

        var adapter = Adapter;
        var platformSerialize = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformSerialize", 2, (_, args) =>
        {
            var target = Unwrap(args[0])!;

            // https://webassembly.github.io/spec/web-api/#serialization: the compiled module is shared by the realms of the agent cluster
            if (target is WebAssemblyModuleObject moduleObject)
            {
                if (adapter.ToBoolean(args[1]))
                    throw adapter.CreateException(ToJsError(new DomException("A WebAssembly.Module could not be stored", "DataCloneError")));

                var moduleHandle = CreateInternalObject();
                Agent.SerializedPlatformObjects.AddOrUpdate(moduleHandle, new SerializedWasmModule(moduleObject, GlobalScope.AgentClusterKey));
                return moduleHandle;
            }

            // https://webassembly.github.io/threads/web-api/#serialization: a shared memory is serialized as its shared data
            // block, as a SharedArrayBuffer (it cannot be stored, and needs the cross-origin isolation)
            if (target is WebAssemblyMemoryObject { IsShared: true } sharedMemory)
            {
                if (adapter.ToBoolean(args[1]))
                    throw adapter.CreateException(ToJsError(new DomException("A shared WebAssembly.Memory could not be stored", "DataCloneError")));

                if (!GlobalScope.CrossOriginIsolated)
                    throw adapter.CreateException(ToJsError(new DomException("A shared WebAssembly.Memory can only be cloned by a cross-origin isolated global", "DataCloneError")));

                var memoryHandle = CreateInternalObject();
                Agent.SerializedPlatformObjects.AddOrUpdate(memoryHandle, new SerializedWasmSharedMemory(sharedMemory.Memory, GlobalScope.AgentClusterKey));
                return memoryHandle;
            }

            if (target is not IStructuredSerializable serializable)
                throw adapter.CreateException(ToJsError(new DomException($"The {WebIdlBindings<TAdapter, TValue>.GetInterface(target.GetType())?.Name ?? target.GetType().Name} object could not be cloned", "DataCloneError")));

            // The media resources of WebCodecs cannot be stored, and stay in their agent cluster
            if (target is IAgentClusterSerializable agentClusterSerializable)
            {
                if (adapter.ToBoolean(args[1]))
                    throw adapter.CreateException(ToJsError(new DomException($"The {WebIdlBindings<TAdapter, TValue>.GetInterface(target.GetType())?.Name ?? target.GetType().Name} object could not be stored", "DataCloneError")));

                object serializedValue;
                try
                {
                    serializedValue = agentClusterSerializable.CloneForStructuredSerialization();
                }
                catch (DomException ex)
                {
                    throw adapter.CreateException(ToJsError(ex));
                }

                var agentClusterHandle = CreateInternalObject();
                Agent.SerializedPlatformObjects.AddOrUpdate(agentClusterHandle, new AgentClusterSerializedObject(serializedValue, GlobalScope.AgentClusterKey));
                return agentClusterHandle;
            }

            // The serialized form is the clone taken now, held by an empty object of the record
            var handle = CreateInternalObject();
            Agent.SerializedPlatformObjects.AddOrUpdate(handle, serializable.CloneForStructuredSerialization());
            return handle;
        }));
        var platformDeserialize = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformDeserialize", 1, (_, args) =>
        {
            var serializedObject = Agent.SerializedPlatformObjects.TryGetValue(args[0], out var value) ? value : null;
            if (serializedObject is SerializedWasmModule serializedModule)
            {
                var module = serializedModule.Module;
                if (serializedModule.AgentCluster is null || !ReferenceEquals(serializedModule.AgentCluster, GlobalScope.AgentClusterKey) || !ReferenceEquals(module.Module.Runtime, WebAssemblyRuntime))
                    throw adapter.CreateException(ToJsError(new DomException("A WebAssembly.Module cannot be deserialized in another agent cluster", "DataCloneError")));

                return GetWrapper(new WebAssemblyModuleObject(module.Module, module.BuiltinSets, module.ImportedStringModule));
            }

            // A new WebAssembly.Memory object of the shared memory, whose buffer is a new SharedArrayBuffer: the modules of
            // the realm can import it
            if (serializedObject is SerializedWasmSharedMemory serializedMemory)
            {
                if (serializedMemory.AgentCluster is null || !ReferenceEquals(serializedMemory.AgentCluster, GlobalScope.AgentClusterKey) || WebAssemblyRuntime is null)
                    throw adapter.CreateException(ToJsError(new DomException("A shared WebAssembly.Memory cannot be deserialized in another agent cluster", "DataCloneError")));

                var memoryObject = new WebAssemblyMemoryObject(serializedMemory.Memory);
                InitializeWasmMemoryObject(memoryObject);
                return GetWrapper(memoryObject);
            }

            // https://fs.spec.whatwg.org/#filesystemhandle-deserialization-steps: the handle is created in this realm
            if (serializedObject is Dom.SerializedFileSystemHandle fileSystemHandle)
                return DeserializeFileSystemHandle(fileSystemHandle);

            if (serializedObject is AgentClusterSerializedObject agentClusterObject)
            {
                if (agentClusterObject.AgentCluster is null || !ReferenceEquals(agentClusterObject.AgentCluster, GlobalScope.AgentClusterKey))
                    throw adapter.CreateException(ToJsError(new DomException("The object cannot be deserialized in another agent cluster", "DataCloneError")));

                serializedObject = agentClusterObject.Value;
            }

            // https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize: a platform object whose
            // interface is not exposed in the realm (e.g. a Blob in a worklet) cannot be deserialized
            object? deserialized;
            try
            {
                deserialized = StructuredClone.Deserialize(serializedObject);
            }
            catch (DomException ex)
            {
                throw adapter.CreateException(ToJsError(ex));
            }

            if (deserialized is not null && WebIdlBindings<TAdapter, TValue>.GetInterface(deserialized.GetType()) is { } binding && !IsInterfaceExposed(binding))
                throw adapter.CreateException(ToJsError(new DomException($"The {binding.Name} object cannot be deserialized: its interface is not exposed in the realm", "DataCloneError")));

            return ToJs(deserialized);
        }));
        var platformCanTransfer = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformCanTransfer", 2, (_, args) =>
        {
            if (Unwrap(args[0]) is not IStructuredTransferable transferable)
                return adapter.FromBoolean(false);

            try
            {
                transferable.ValidateTransfer(serialized: adapter.ToBoolean(args[1]));
            }
            catch (DomException ex)
            {
                throw adapter.CreateException(ToJsError(ex));
            }

            return adapter.FromBoolean(true);
        }));
        var platformTransfer = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformTransfer", 1, (_, args) =>
        {
            // The data of the transferred object is held by an empty object of the record, as the serialized platform objects
            var handle = CreateInternalObject();
            Agent.SerializedPlatformObjects.AddOrUpdate(handle, StructuredClone.Transfer((IStructuredTransferable)Unwrap(args[0])!));
            return handle;
        }));
        var dataCloneError = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("dataCloneError", 1, (_, args) => ToJsError(new DomException(adapter.ToString(args[0]), "DataCloneError"))));

        var scriptPlatformObjects = Agent.StreamInternals ??= CreateInternalSlotMap();
        var fetchPlatformObjects = Agent.FetchInternals ??= CreateInternalSlotMap();
        var observablePlatformObjects = Agent.ObservableInternals ??= CreateInternalSlotMap();
        var cryptoPlatformObjects = Agent.CryptoInternals ??= CreateInternalSlotMap();
        var platformDeserializeCryptoKey = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformDeserializeCryptoKey", 1, (_, args) => DeserializeCryptoKey(args[0])));
        var setErrorStack = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("setErrorStack", 2, (_, args) => adapter.FromBoolean(adapter.TrySetErrorStack(args[0], adapter.ToString(args[1])))));

        var classify = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("classify", 1, (_, args) => adapter.FromNumber((int)GetStructuredCloneKind(args[0]))));
        var isLengthTracking = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("isLengthTracking", 1, (_, args) => adapter.FromBoolean(adapter.IsLengthTrackingView(args[0]))));
        var kinds = Adapter.CreateObject(Adapter.Null);
        foreach (var kind in Enum.GetValues<StructuredCloneKind>())
        {
            SetMember(kinds, System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(kind.ToString()), Adapter.FromNumber((int)kind));
        }

        // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal: the data block of a
        // SharedArrayBuffer is held by an empty object of the record, as the serialized platform objects
        var platformShareBuffer = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformShareBuffer", 1, (_, args) =>
        {
            var handle = CreateInternalObject();
            Agent.SerializedPlatformObjects.AddOrUpdate(handle, new SerializedSharedArrayBuffer(adapter.GetSharedDataBlock(args[0]), args[0], Agent, GlobalScope.AgentClusterKey));
            return handle;
        }));

        // https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize
        var platformReceiveBuffer = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformReceiveBuffer", 3, (_, args) =>
        {
            if (!Agent.SerializedPlatformObjects.TryGetValue(args[0], out var value) || value is not SerializedSharedArrayBuffer serialized)
                throw adapter.CreateException(ToJsError(new DomException("The SharedArrayBuffer could not be deserialized", "DataCloneError")));

            if (serialized.AgentCluster is null || !ReferenceEquals(serialized.AgentCluster, GlobalScope.AgentClusterKey))
                throw adapter.CreateException(ToJsError(new DomException("A SharedArrayBuffer cannot be deserialized in another agent cluster", "DataCloneError")));

            // A fixed-length buffer keeps its byte length (e.g. the buffer of a shared WebAssembly.Memory, a fixed-length
            // view of a growable data block): [[ArrayBufferByteLength]] is the one of the serialized buffer
            if (serialized.DataBlock is { } fixedLengthDataBlock && adapter.IsUndefined(args[2]) && adapter.CreateFixedLengthSharedArrayBuffer(fixedLengthDataBlock, (int)adapter.ToNumber(args[1])) is { } fixedLengthBuffer)
                return fixedLengthBuffer;

            if (serialized.DataBlock is { } sharedDataBlock && adapter.CreateSharedArrayBuffer(sharedDataBlock) is { } sharedBuffer)
                return sharedBuffer;

            if (serialized.DataBlock is { } dataBlock && SharedArrayBufferConstructor is { } constructor)
            {
                TValue[] arguments = [args[1]];
                if (!adapter.IsUndefined(args[2]))
                {
                    var options = CreateInternalObject();
                    SetMember(options, "maxByteLength", args[2]);
                    arguments = [args[1], options];
                }

                var buffer = adapter.Construct(constructor, arguments, constructor);
                if (adapter.SetSharedDataBlock(buffer, dataBlock))
                    return buffer;
            }

            // The engines that cannot share the data block of a buffer: the buffer itself, in the same engine instance
            if (ReferenceEquals(serialized.Agent, Agent) && TryAsValue(serialized.Value, out var sameBuffer))
                return sameBuffer;

            throw adapter.CreateException(ToJsError(new DomException("A SharedArrayBuffer could not be sent to another agent", "DataCloneError")));
        }));

        // The functions of Streams.js that transfer the streams (https://streams.spec.whatwg.org/#transferrable-streams),
        // evaluated when a stream is first transferred or received
        var platformStreams = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformStreams", 0, (_, _) => GetStreamTransferSupport()));

        var helpers = Adapter.Call(EvaluateBuiltIn(StructuredCloneScript), Adapter.Undefined, [BuiltInIntrinsics, kinds, classify, isLengthTracking, platformSerialize, platformDeserialize, platformCanTransfer, platformTransfer, dataCloneError, Adapter.FromBoolean(GlobalScope.CrossOriginIsolated), scriptPlatformObjects, fetchPlatformObjects, observablePlatformObjects, cryptoPlatformObjects, platformDeserializeCryptoKey, setErrorStack, SharedArrayBufferConstructor ?? Adapter.Undefined, platformShareBuffer, platformReceiveBuffer, platformStreams]);
        helper = (Adapter.Get(helpers, Adapter.FromString("serialize")), Adapter.Get(helpers, Adapter.FromString("deserialize")));
        _structuredClone = helper;
        return helper;
    }

    /// <summary>A value serialized by a realm: the record created by the structured clone helper.</summary>
    private sealed class SerializedRecord(TValue value)
    {
        public TValue Value { get; } = value;
    }
}

/// <summary>
/// A value serialized for another agent (<see cref="ScriptEngine.StructuredSerializeForAgent"/>), as .NET values, so that the
/// realm of another engine instance can deserialize it: a common value (a primitive or a <see cref="SerializedCommonObject"/>),
/// or the records of the structured clone helper (<see cref="ExportedRecord"/>).
/// </summary>
internal sealed class AgentSerializedValue(object? root)
{
    public object? Root { get; } = root;
}

/// <summary>A record of the structured clone helper: its fields in order.</summary>
internal sealed class ExportedRecord
{
    public List<KeyValuePair<string, object?>> Fields { get; } = [];
}

/// <summary>
/// A serialized <c>SharedArrayBuffer</c>: its data block (shared by the engine instances of the adapter, null when the
/// engine cannot share it), the buffer itself (for the same engine instance) and the agent cluster of the realm that
/// serialized it.
/// </summary>
internal sealed class SerializedSharedArrayBuffer(object? dataBlock, object value, object agent, object? agentCluster)
{
    public object? DataBlock { get; } = dataBlock;

    public object Value { get; } = value;

    public object Agent { get; } = agent;

    public object? AgentCluster { get; } = agentCluster;
}

/// <summary>The serialized form of a platform object (or the data of a transferred object) of a record.</summary>
internal sealed class ExportedPlatformObject(object? value)
{
    public object? Value { get; } = value;
}
