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
        (function (intrinsics, platformSerialize, platformDeserialize, platformCanTransfer, platformTransfer, dataCloneError, crossOriginIsolated, scriptPlatformObjects, fetchPlatformObjects, cryptoPlatformObjects, platformDeserializeCryptoKey, hasInternalSlot, setErrorStack, SharedArrayBuffer_, platformShareBuffer, platformReceiveBuffer, platformStreams) {
          'use strict';
          // The intrinsics of the realm (Intrinsics.js), read when the realm was created: this script is evaluated on first
          // use, after the page may have replaced the functions of the global object (e.g. WeakMap.prototype.get, which would
          // receive the maps of the internal slots, or Map.prototype.set and the array iterator, which would receive the
          // records, such as the key material of a CryptoKey). The loops do not use the iterators, and the property
          // descriptors have no prototype (a getter of Object.prototype would read them).
          const {
            apply, getOwnPropertyDescriptor, defineProperty, ownKeys, ObjectCreate: objectCreate, ObjectKeys: keys, hasOwn, objectToString, ArrayIsArray: isArray,
            booleanValueOf, numberValueOf, stringValueOf, bigIntValueOf, symbolValueOf, dateGetTime, regExpSource, regExpFlags,
            arrayBufferByteLength, arrayBufferSlice, arrayBufferResizable, arrayBufferMaxByteLength, arrayBufferDetached, arrayBufferResize, arrayBufferTransfer,
            typedArrayName, typedArrayBuffer, typedArrayByteOffset, typedArrayLength, typedArrayKeys, typedArraySet, typedArraySlice, typedArrayConstructors,
            dataViewBuffer, dataViewByteOffset, dataViewByteLength, Map_, mapSize, mapEntries, mapSet, mapGet, mapHas, mapIteratorNext,
            setSize, setValues, setAdd, setIteratorNext, weakMapHas, weakSetHas, weakMapGet, errorStackGetter, String_,
          } = intrinsics;
          const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
          const tryCall = (f, v) => { try { return { ok: true, value: apply(f, v, []) }; } catch { return { ok: false }; } };
          const regExpPrototype = intrinsics.RegExp_.prototype;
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
            __proto__: null, Boolean: intrinsics.Boolean_, Number: intrinsics.Number_, String: String_, Date: intrinsics.Date_, RegExp: intrinsics.RegExp_, ArrayBuffer: intrinsics.ArrayBuffer_,
            DataView: intrinsics.DataView_, Map: Map_, Set: intrinsics.Set_, Array: intrinsics.Array_, Object: intrinsics.Object_, Uint8Array: intrinsics.Uint8Array_,
          };
          const typedArrayNames = ownKeys(typedArrayConstructors);
          for (let i = 0; i < typedArrayNames.length; i++) constructors[typedArrayNames[i]] = typedArrayConstructors[typedArrayNames[i]];

          const hasSlot = (f, v) => f !== null && tryCall(f, v).ok;

          // The intrinsic functions that throw when their this value does not have an internal slot (JsInternalSlot): the
          // host tells whether the value has the slot, so that the function is not called when it would throw (a thrown
          // exception is slow, and most cloned objects are ordinary objects)
          const slots = { boolean: 0, number: 1, bigInt: 2, string: 3, symbol: 4, date: 5, arrayBuffer: 6, sharedArrayBuffer: 7, dataView: 8, map: 9, set: 10, weakMap: 11, weakSet: 12 };
          const notOk = { ok: false };
          const tryCallSlot = (slot, f, v) => f === null || (hasInternalSlot !== null && !hasInternalSlot(v, slot)) ? notOk : tryCall(f, v);
          const hasSlotOf = (slot, f, v) => tryCallSlot(slot, f, v).ok;
          const isResizable = (buffer) => hasSlotOf(slots.arrayBuffer, arrayBufferByteLength, buffer) && apply(arrayBufferResizable, buffer, []);

          // Whether a view of a resizable ArrayBuffer tracks the length of its buffer ([[ArrayLength]] or [[ByteLength]] is
          // auto). JavaScript does not expose it: the buffer is resized by one element and back, which is not observable
          // (the view is not out of bounds, and the bytes are restored).
          const isLengthTracking = (buffer, getLength, elementSize) => {
            if (!isResizable(buffer)) return false;
            const byteLength = apply(arrayBufferByteLength, buffer, []);
            const length = getLength();
            if (byteLength + elementSize <= apply(arrayBufferMaxByteLength, buffer, [])) {
              apply(arrayBufferResize, buffer, [byteLength + elementSize]);
              try { return getLength() !== length; } finally { apply(arrayBufferResize, buffer, [byteLength]); }
            }
            if (byteLength < elementSize) return false;
            const bytes = new constructors.Uint8Array(buffer);
            const tail = apply(typedArraySlice, bytes, [byteLength - elementSize]);
            apply(arrayBufferResize, buffer, [byteLength - elementSize]);
            try { const result = tryCall(getLength); return result.ok && result.value === length - 1; }
            finally { apply(arrayBufferResize, buffer, [byteLength]); apply(typedArraySet, new constructors.Uint8Array(buffer), [tail, byteLength - elementSize]); }
          };
          const serializeProperties = (value, record, memory) => {
            record.p = [];
            const propertyKeys = keys(value);
            for (let i = 0; i < propertyKeys.length; i++) {
              const key = propertyKeys[i];
              if (apply(hasOwn, value, [key])) append(record.p, [key, serialize(value[key], memory)]);
            }
          };

          // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal
          function serialize(value, memory) {
            const type = typeof value;
            if (type === 'symbol') throw dataCloneError('A symbol could not be cloned');
            if ((type !== 'object' && type !== 'function') || value === null) return { t: 'primitive', v: value };
            if (apply(mapHas, memory, [value])) return apply(mapGet, memory, [value]);
            const record = objectCreate(null);
            apply(mapSet, memory, [value, record]);
            let result;
            if ((result = tryCallSlot(slots.boolean, booleanValueOf, value)).ok) { record.t = 'Boolean'; record.v = result.value; }
            else if ((result = tryCallSlot(slots.number, numberValueOf, value)).ok) { record.t = 'Number'; record.v = result.value; }
            else if ((result = tryCallSlot(slots.bigInt, bigIntValueOf, value)).ok) { record.t = 'BigInt'; record.v = result.value; }
            else if ((result = tryCallSlot(slots.string, stringValueOf, value)).ok) { record.t = 'String'; record.v = result.value; }
            else if (hasSlotOf(slots.symbol, symbolValueOf, value)) throw dataCloneError('A Symbol object could not be cloned');
            else if ((result = tryCallSlot(slots.date, dateGetTime, value)).ok) { record.t = 'Date'; record.v = result.value; }
            else if (value !== regExpPrototype && hasSlot(regExpFlags, value) && apply(objectToString, value, []) === '[object RegExp]') {
              record.t = 'RegExp'; record.source = apply(regExpSource, value, []); record.flags = apply(regExpFlags, value, []);
            }
            else if (hasSlotOf(slots.arrayBuffer, arrayBufferByteLength, value)) {
              let copy;
              try { copy = apply(arrayBufferSlice, value, [0]); } catch { throw dataCloneError('A detached ArrayBuffer could not be cloned'); }
              record.t = 'ArrayBuffer'; record.v = copy;
              if (apply(arrayBufferResizable, value, [])) record.maxByteLength = apply(arrayBufferMaxByteLength, value, []);
            }
            else if (hasSlotOf(slots.sharedArrayBuffer, sharedArrayBufferByteLength, value)) {
              // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal: a SharedArrayBuffer
              // can only be serialized when the current settings object is cross-origin isolated
              if (!crossOriginIsolated) throw dataCloneError('A SharedArrayBuffer could not be cloned: the document is not cross-origin isolated');
              if (forStorage) throw dataCloneError('A SharedArrayBuffer could not be stored');
              // The data block is shared (with the agent cluster of the realm), the length is the current one
              record.t = 'SharedArrayBuffer'; record.v = platformShareBuffer(value); record.byteLength = apply(sharedArrayBufferByteLength, value, []);
              if (sharedArrayBufferGrowable !== null && apply(sharedArrayBufferGrowable, value, [])) record.maxByteLength = apply(sharedArrayBufferMaxByteLength, value, []);
            }
            else if ((result = tryCall(typedArrayName, value)).ok && result.value !== undefined) {
              // An out of bounds view (its buffer was shrunk) throws
              if (!tryCall(typedArrayKeys, value).ok) throw dataCloneError('An out of bounds or detached typed array could not be cloned');
              const buffer = apply(typedArrayBuffer, value, []);
              record.t = 'TypedArray'; record.name = result.value;
              record.buffer = serialize(buffer, memory);
              record.byteOffset = apply(typedArrayByteOffset, value, []); record.length = apply(typedArrayLength, value, []);
              if (isLengthTracking(buffer, () => apply(typedArrayLength, value, []), constructors[record.name].BYTES_PER_ELEMENT)) record.length = undefined;
            }
            else if ((result = tryCallSlot(slots.dataView, dataViewBuffer, value)).ok) {
              const buffer = result.value;
              const byteLength = tryCall(dataViewByteLength, value);
              if (!byteLength.ok) throw dataCloneError('An out of bounds or detached DataView could not be cloned');
              record.t = 'DataView'; record.buffer = serialize(buffer, memory);
              record.byteOffset = apply(dataViewByteOffset, value, []); record.byteLength = byteLength.value;
              if (isLengthTracking(buffer, () => apply(dataViewByteLength, value, []), 1)) record.byteLength = undefined;
            }
            else if (hasSlotOf(slots.map, mapSize, value)) {
              record.t = 'Map'; record.entries = [];
              // The entries are read before they are serialized (the serialization of a value can change the map)
              const entries = [];
              const iterator = apply(mapEntries, value, []);
              for (let step = apply(mapIteratorNext, iterator, []); !step.done; step = apply(mapIteratorNext, iterator, [])) append(entries, step.value);
              for (let i = 0; i < entries.length; i++) append(record.entries, [serialize(entries[i][0], memory), serialize(entries[i][1], memory)]);
            }
            else if (hasSlotOf(slots.set, setSize, value)) {
              record.t = 'Set'; record.values = [];
              const values = [];
              const iterator = apply(setValues, value, []);
              for (let step = apply(setIteratorNext, iterator, []); !step.done; step = apply(setIteratorNext, iterator, [])) append(values, step.value);
              for (let i = 0; i < values.length; i++) append(record.values, serialize(values[i], memory));
            }
            else if (apply(objectToString, value, []) === '[object Error]') {
              record.t = 'Error';
              const name = value.name;
              record.name = apply(hasOwn, errorConstructors, [name]) ? name : 'Error';
              const message = getOwnPropertyDescriptor(value, 'message');
              if (message !== undefined && apply(hasOwn, message, ['value'])) record.message = String_(message.value);
              // The stack trace ([[Stack]] of https://tc39.es/proposal-error-stack-accessor/): an own data property (e.g. a
              // stack set by the engine or by the code), else the Error.prototype.stack accessor
              const stack = getOwnPropertyDescriptor(value, 'stack');
              if (stack !== undefined) { if (apply(hasOwn, stack, ['value']) && typeof stack.value === 'string') record.stack = stack.value; }
              else if (errorStackGetter !== null && (result = tryCall(errorStackGetter, value)).ok && typeof result.value === 'string') record.stack = result.value;
              if (apply(hasOwn, value, ['cause'])) record.cause = serialize(value.cause, memory);
            }
            else if (isArray(value)) { record.t = 'Array'; record.length = value.length; serializeProperties(value, record, memory); }
            else if ((result = platformSerialize(value, forStorage)) !== undefined) {
              record.t = 'Platform'; record.v = result;
              // A platform object with an [[ErrorData]] internal slot (a DOMException) keeps its stack trace: the
              // Error.prototype.stack getter returns a string only for such objects
              if (errorStackGetter !== null && (result = tryCall(errorStackGetter, value)).ok && typeof result.value === 'string') {
                const stack = getOwnPropertyDescriptor(value, 'stack');
                if (stack === undefined) record.stack = result.value;
                else if (apply(hasOwn, stack, ['value']) && typeof stack.value === 'string') record.stack = stack.value;
              }
            }
            // The CryptoKey objects (WebCrypto.js) are serializable (https://w3c.github.io/webcrypto/#cryptokey-interface-serialization)
            else if (cryptoPlatformObjects !== null && (result = apply(weakMapGet, cryptoPlatformObjects, [value])) !== undefined) {
              if (result.kind !== 'CryptoKey') throw dataCloneError(`The ${result.kind} object could not be cloned`);
              record.t = 'CryptoKey'; record.v = result.realm.serializeKey(result);
            }
            // The platform objects implemented in JavaScript (Streams.js: the streams, their readers and controllers...;
            // Fetch.js: Request and Response) are not serializable (the streams are only transferable)
            else if ((result = apply(weakMapGet, scriptPlatformObjects, [value])) !== undefined) throw dataCloneError(`The ${result.kind} object could not be cloned`);
            else if (fetchPlatformObjects !== null && (result = apply(weakMapGet, fetchPlatformObjects, [value])) !== undefined) throw dataCloneError(`The ${result.kind} object could not be cloned`);
            else if (type === 'function') throw dataCloneError('A function could not be cloned');
            else if (hasSlotOf(slots.weakMap, weakMapHas, value) || hasSlotOf(slots.weakSet, weakSetHas, value)) throw dataCloneError('The object could not be cloned');
            else { record.t = 'Object'; serializeProperties(value, record, memory); }
            return record;
          }

          // https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize
          function deserialize(record, memory) {
            if (record.t === 'primitive') return record.v;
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
                value = 'maxByteLength' in record ? new constructors.ArrayBuffer(byteLength, { maxByteLength: record.maxByteLength }) : new constructors.ArrayBuffer(byteLength);
                apply(typedArraySet, new constructors.Uint8Array(value), [new constructors.Uint8Array(record.v)]);
                break;
              }
              // A new SharedArrayBuffer object of the realm, which shares the data block (it throws in another agent cluster)
              case 'SharedArrayBuffer': value = platformReceiveBuffer(record.v, record.byteLength, record.maxByteLength); break;
              case 'TypedArray': {
                const buffer = deserialize(record.buffer, memory);
                value = new constructors[record.name](buffer, record.byteOffset, record.length);
                break;
              }
              case 'DataView': {
                const buffer = deserialize(record.buffer, memory);
                value = new constructors.DataView(buffer, record.byteOffset, record.byteLength);
                break;
              }
              case 'Map':
                value = new constructors.Map();
                apply(mapSet, memory, [record, value]);
                for (let i = 0; i < record.entries.length; i++) apply(mapSet, value, [deserialize(record.entries[i][0], memory), deserialize(record.entries[i][1], memory)]);
                return value;
              case 'Set':
                value = new constructors.Set();
                apply(mapSet, memory, [record, value]);
                for (let i = 0; i < record.values.length; i++) apply(setAdd, value, [deserialize(record.values[i], memory)]);
                return value;
              case 'Error':
                value = new errorConstructors[record.name]();
                if ('message' in record) defineProperty(value, 'message', dataProperty(record.message, false));
                // The engines without a [[Stack]] internal slot have a stack own property
                if ('stack' in record && !setErrorStack(value, record.stack)) defineProperty(value, 'stack', dataProperty(record.stack, false));
                if ('cause' in record) {
                  apply(mapSet, memory, [record, value]);
                  defineProperty(value, 'cause', dataProperty(deserialize(record.cause, memory), false));
                  return value;
                }
                break;
              case 'Array':
                value = new constructors.Array(record.length);
                apply(mapSet, memory, [record, value]);
                for (let i = 0; i < record.p.length; i++) defineProperty(value, record.p[i][0], dataProperty(deserialize(record.p[i][1], memory), true));
                return value;
              case 'Object':
                value = new constructors.Object();
                apply(mapSet, memory, [record, value]);
                for (let i = 0; i < record.p.length; i++) defineProperty(value, record.p[i][0], dataProperty(deserialize(record.p[i][1], memory), true));
                return value;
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
          function serializeWithTransfer(value, transferList) {
            const memory = new Map_();
            const buffers = [];
            const platformObjects = [];
            const streams = [];
            for (let i = 0; i < transferList.length; i++) {
              const transferable = transferList[i];
              if (apply(mapHas, memory, [transferable])) throw dataCloneError('An object could not be transferred twice');
              if (hasSlotOf(slots.arrayBuffer, arrayBufferByteLength, transferable)) {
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

            const serialized = serialize(value, memory);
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

          // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeforstorage (e.g. the state of the
          // history entries)
          let forStorage = false;
          return {
            serialize: (value, transferList, storage) => {
              forStorage = storage;
              try { return transferList.length === 0 ? serialize(value, new Map_()) : serializeWithTransfer(value, transferList); }
              finally { forStorage = false; }
            },
            deserialize: (record) => deserialize(record, new Map_()),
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
        TValue record;
        if (serialized is SerializedRecord serializedRecord)
        {
            record = serializedRecord.Value;
        }
        else if (serialized is AgentSerializedValue agentValue)
        {
            // A value serialized by another agent: its records are created in this realm
            record = Adapter.RunInRealm(EngineRealm, () => ImportRecord(agentValue.Root, new Dictionary<object, TValue>(ReferenceEqualityComparer.Instance)));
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
        var record = (SerializedRecord)StructuredSerialize(value, transferList, forStorage);
        return new AgentSerializedValue(ExportRecord(record.Value, new Dictionary<TValue, object?>(ReferenceEqualityComparer.Instance)));
    }

    private object? ExportRecord(TValue value, Dictionary<TValue, object?> memory)
    {
        var adapter = Adapter;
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

        if (Agent.SerializedPlatformObjects.TryGetValue(value, out var platformObject))
        {
            var exported = new ExportedPlatformObject(platformObject);
            memory[value] = exported;
            return exported;
        }

        if (adapter.TryGetBufferSource(value, out var kind, out var isShared, out var bytes))
        {
            // The memory of a SharedArrayBuffer cannot be shared with another engine
            if (isShared || kind != JsBufferKind.ArrayBuffer)
                throw new DomException("A SharedArrayBuffer could not be sent to another agent", "DataCloneError");

            var copy = bytes.ToArray();
            memory[value] = copy;
            return copy;
        }

        if (adapter.IsArray(value))
        {
            var length = (int)adapter.ToNumber(adapter.Get(value, Key("length")));
            var array = new object?[length];
            memory[value] = array;
            for (var i = 0; i < length; i++)
            {
                array[i] = ExportRecord(adapter.Get(value, adapter.FromNumber(i)), memory);
            }

            return array;
        }

        var record = new ExportedRecord();
        memory[value] = record;
        foreach (var key in adapter.OwnKeys(value))
        {
            if (adapter.IsString(key))
            {
                record.Fields.Add(new(adapter.AsString(key), ExportRecord(adapter.Get(value, key), memory)));
            }
        }

        return record;
    }

    private TValue ImportRecord(object? value, Dictionary<object, TValue> memory)
    {
        var adapter = Adapter;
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

        switch (value)
        {
            case byte[] bytes:
            {
                var buffer = adapter.CreateArrayBuffer(bytes);
                memory[value] = buffer;
                return buffer;
            }

            case object?[] items:
            {
                var values = new TValue[items.Length];
                for (var i = 0; i < items.Length; i++)
                {
                    values[i] = ImportRecord(items[i], memory);
                }

                var array = adapter.CreateArray(values);
                memory[value] = array;
                return array;
            }

            case ExportedPlatformObject platformObject:
            {
                var handle = CreateObject();
                memory[value] = handle;
                if (platformObject.Value is { } data)
                {
                    Agent.SerializedPlatformObjects.AddOrUpdate(handle, data);
                }

                return handle;
            }

            case ExportedRecord exportedRecord:
            {
                // The records have no prototype and their fields are data properties, as the records of this realm: the
                // members of Object.prototype (e.g. a setter or a getter that the page defined) do not receive them
                var record = adapter.CreateObject(adapter.Null);
                memory[value] = record;
                foreach (var (key, field) in exportedRecord.Fields)
                {
                    SetMember(record, key, ImportRecord(field, memory));
                }

                return record;
            }

            default:
                throw new DomException("The value could not be deserialized", "DataCloneError");
        }
    }

    private (TValue Serialize, TValue Deserialize) GetStructuredCloneHelper()
    {
        if (_structuredClone is { } helper)
            return helper;

        var adapter = Adapter;
        var platformSerialize = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformSerialize", 2, (_, args) =>
        {
            if (Unwrap(args[0]) is not { } target)
                return adapter.Undefined;

            // https://webassembly.github.io/spec/web-api/#serialization: the compiled module is shared by the realms of the agent cluster
            if (target is WebAssemblyModuleObject moduleObject)
            {
                if (adapter.ToBoolean(args[1]))
                    throw adapter.CreateException(ToJsError(new DomException("A WebAssembly.Module could not be stored", "DataCloneError")));

                var moduleHandle = CreateObject();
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

                var memoryHandle = CreateObject();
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

                var agentClusterHandle = CreateObject();
                Agent.SerializedPlatformObjects.AddOrUpdate(agentClusterHandle, new AgentClusterSerializedObject(serializedValue, GlobalScope.AgentClusterKey));
                return agentClusterHandle;
            }

            // The serialized form is the clone taken now, held by an empty object of the record
            var handle = CreateObject();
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
            var handle = CreateObject();
            Agent.SerializedPlatformObjects.AddOrUpdate(handle, StructuredClone.Transfer((IStructuredTransferable)Unwrap(args[0])!));
            return handle;
        }));
        var dataCloneError = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("dataCloneError", 1, (_, args) => ToJsError(new DomException(adapter.ToString(args[0]), "DataCloneError"))));

        var scriptPlatformObjects = Agent.StreamInternals ??= CreateInternalSlotMap();
        var fetchPlatformObjects = Agent.FetchInternals ??= CreateInternalSlotMap();
        var cryptoPlatformObjects = Agent.CryptoInternals ??= CreateInternalSlotMap();
        var platformDeserializeCryptoKey = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformDeserializeCryptoKey", 1, (_, args) => DeserializeCryptoKey(args[0])));
        var setErrorStack = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("setErrorStack", 2, (_, args) => adapter.FromBoolean(adapter.TrySetErrorStack(args[0], adapter.ToString(args[1])))));

        // null when the adapter cannot tell whether a value has an internal slot
        var hasInternalSlot = Adapter.HasInternalSlot(Adapter.Undefined, JsInternalSlot.BooleanData) is null
            ? Adapter.Null
            : Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("hasInternalSlot", 2, (_, args) => adapter.FromBoolean(adapter.HasInternalSlot(args[0], (JsInternalSlot)(int)adapter.ToNumber(args[1])) ?? true)));
        // https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal: the data block of a
        // SharedArrayBuffer is held by an empty object of the record, as the serialized platform objects
        var platformShareBuffer = Adapter.RunInRealm(EngineRealm, () => adapter.CreateFunction("platformShareBuffer", 1, (_, args) =>
        {
            var handle = CreateObject();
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
                    var options = CreateObject();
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

        var helpers = Adapter.Call(EvaluateBuiltIn(StructuredCloneScript), Adapter.Undefined, [BuiltInIntrinsics, platformSerialize, platformDeserialize, platformCanTransfer, platformTransfer, dataCloneError, Adapter.FromBoolean(GlobalScope.CrossOriginIsolated), scriptPlatformObjects, fetchPlatformObjects, cryptoPlatformObjects, platformDeserializeCryptoKey, hasInternalSlot, setErrorStack, SharedArrayBufferConstructor ?? Adapter.Undefined, platformShareBuffer, platformReceiveBuffer, platformStreams]);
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
/// A value serialized for another agent (<see cref="ScriptEngine.StructuredSerializeForAgent"/>): the records of the
/// structured clone helper as .NET values, so that the realm of another engine instance can deserialize it.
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
