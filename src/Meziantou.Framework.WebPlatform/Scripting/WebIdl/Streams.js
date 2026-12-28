// The Streams Standard (https://streams.spec.whatwg.org/), the stream interfaces of the Encoding Standard
// (https://encoding.spec.whatwg.org/#interface-mixin-genericTransformStream) and Blob.stream()
// (https://w3c.github.io/FileAPI/#blob-get-stream), implemented in JavaScript with the primitives of the engine.
//
// The script is evaluated once per realm, when a stream interface is first used. It is a function called with the hooks
// of the host, and returns the interface objects and the functions used by the platform objects. The internal slots of
// the objects are stored in records (objects without prototype) associated with the objects by a WeakMap, so they are not
// observable. The intrinsics are captured when the script is evaluated, so the algorithms are not affected by the
// objects patched by the user code (e.g. Promise.prototype.then).
(function (hooks) {
  'use strict';

  // ------------------------------------------------------------------------------------------------------------------
  // Intrinsics
  // ------------------------------------------------------------------------------------------------------------------

  // The intrinsics of the realm, read when the realm was created (Intrinsics.js): the page may have patched the global
  // object before this script is evaluated
  const {
    apply, ObjectCreate, defineProperty, getOwnPropertyDescriptor, getPrototypeOf, ReflectSetPrototypeOf, MathMin, MathMax, MathTrunc,
    NumberIsNaN, DateNow, TypeError_, RangeError_, Promise_, promiseThen, promiseReject: promiseRejectFunction, promiseWithResolvers, weakMapGet, weakMapSet,
    Set_, setAdd, setDelete, setHas, setClear, setToList, SymbolAsyncIterator, SymbolIterator, SymbolToStringTag, ArrayBuffer_, arrayBufferByteLength,
    arrayBufferDetached, arrayBufferResizable, arrayBufferTransfer, Uint8Array_, DataView_, typedArrayPrototype, typedArrayName,
    typedArrayBuffer, typedArrayByteOffset, typedArrayByteLength, typedArrayLength, typedArraySet, dataViewBuffer, dataViewByteOffset,
    dataViewByteLength, typedArrayConstructors, stringCharCodeAt: StringPrototypeCharCodeAt, stringSlice, uncurryThis, createDataProperty,
    createList, defineInterface, adopt,
  } = hooks.intrinsics;

  // The arguments of the calls without argument (the functions receive a copy)
  const noArguments = [];
  const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
  // %SharedArrayBuffer% (the global object has no SharedArrayBuffer property when the agent cluster is not cross-origin isolated)
  const sharedArrayBufferByteLength = typeof hooks.SharedArrayBuffer === 'function' ? getter(hooks.SharedArrayBuffer.prototype, 'byteLength') : null;
  const AsyncIteratorPrototype = getPrototypeOf(getPrototypeOf(async function* () {}).prototype);
  const elementSizes = ObjectCreate(null);
  const typedArraySizes = [['Int8Array', 1], ['Uint8Array', 1], ['Uint8ClampedArray', 1], ['Int16Array', 2], ['Uint16Array', 2], ['Int32Array', 4], ['Uint32Array', 4], ['Float16Array', 2], ['Float32Array', 4], ['Float64Array', 8], ['BigInt64Array', 8], ['BigUint64Array', 8]];
  for (let i = 0; i < typedArraySizes.length; i++) {
    const name = typedArraySizes[i][0];
    if (typedArrayConstructors[name] !== undefined) elementSizes[name] = typedArraySizes[i][1];
  }

  const { AbortController: AbortController_, TextDecoder: TextDecoder_ } = hooks.interfaces;
  // The original members of the interfaces (not the properties of the prototypes, which the page can replace)
  const {
    'AbortController.signal': abortControllerSignal, 'AbortController.abort': abortControllerAbort, 'AbortSignal.aborted': abortSignalAborted,
    'AbortSignal.reason': abortSignalReason, 'TextDecoder.encoding': textDecoderEncoding, 'TextDecoder.fatal': textDecoderFatal,
    'TextDecoder.ignoreBOM': textDecoderIgnoreBOM, 'TextDecoder.decode': textDecoderDecode,
  } = hooks.members;
  const addAbortAlgorithm = hooks.addAbortAlgorithm;
  const bindCallbackContext = hooks.bindCallbackContext;

  // ------------------------------------------------------------------------------------------------------------------
  // Internal slots
  // ------------------------------------------------------------------------------------------------------------------

  // The records are shared by the realms of the agent (e.g. a stream of an iframe can be read with the methods of the
  // parent document). An object created by an algorithm is created in the realm of the stream it is created for (the
  // relevant realm), whose interfaces are in record.realm.
  const internals = hooks.internals;
  const getInternals = uncurryThis(weakMapGet);
  const setInternals = uncurryThis(weakMapSet);
  const addToSet = uncurryThis(setAdd);
  const deleteFromSet = uncurryThis(setDelete);
  const isInSet = uncurryThis(setHas);
  const clearSet = uncurryThis(setClear);
  // The length of a Uint8Array of the implementation
  const getByteLength = uncurryThis(typedArrayByteLength);
  const isObject = (value) => (typeof value === 'object' && value !== null) || typeof value === 'function';

  // Creates the record of the internal slots of an object
  function createRecord(object, kind, objectRealm = realm) {
    const record = ObjectCreate(null);
    record.kind = kind;
    record.object = object;
    record.realm = objectRealm;
    setInternals(internals, object, record);
    return record;
  }

  function getRecord(object, kind) {
    if (!isObject(object)) return undefined;
    const record = getInternals(internals, object);
    return record !== undefined && record.kind === kind ? record : undefined;
  }

  // The brand check of an operation or attribute (https://webidl.spec.whatwg.org/#dfn-create-operation-function)
  function thisRecord(object, kind) {
    const record = getRecord(object, kind);
    if (record === undefined) throw new TypeError_(`Illegal invocation: 'this' does not implement interface ${kind}`);
    return record;
  }

  // A FIFO list (the queues and the lists of requests of the specification)
  class List {
    constructor() {
      this.items = createList();
      this.head = 0;
    }

    get size() { return this.items.length - this.head; }

    append(item) { this.items[this.items.length] = item; }

    peek() { return this.items[this.head]; }

    shift() {
      const item = this.items[this.head];
      this.items[this.head] = undefined;
      this.head++;
      if (this.head === this.items.length) {
        this.items.length = 0;
        this.head = 0;
      } else if (this.head >= 1024) {
        const items = createList();
        for (let i = this.head; i < this.items.length; i++) items[items.length] = this.items[i];
        this.items = items;
        this.head = 0;
      }

      return item;
    }

    toArray() {
      const result = createList();
      for (let i = this.head; i < this.items.length; i++) result[result.length] = this.items[i];
      return result;
    }
  }

  // The assignments of the constructor do not reach the accessors that the page adds to Object.prototype
  ReflectSetPrototypeOf(List.prototype, null);

  // ------------------------------------------------------------------------------------------------------------------
  // Promises (https://webidl.spec.whatwg.org/#es-promise-manipulation)
  // ------------------------------------------------------------------------------------------------------------------

  const noop = () => {};

  // A promise with its resolving functions and its state
  function newPromise() {
    const capability = apply(promiseWithResolvers, Promise_, noArguments);
    return { __proto__: null, promise: capability.promise, resolve: capability.resolve, reject: capability.reject, state: 'pending' };
  }

  function resolvePromise(deferred, value) {
    if (deferred.state !== 'pending') return;
    deferred.state = 'fulfilled';
    deferred.resolve(value);
  }

  function rejectPromise(deferred, reason) {
    if (deferred.state !== 'pending') return;
    deferred.state = 'rejected';
    deferred.reject(reason);
  }

  function resolvedDeferred(value) {
    const deferred = newPromise();
    resolvePromise(deferred, value);
    return deferred;
  }

  function rejectedDeferred(reason) {
    const deferred = newPromise();
    rejectPromise(deferred, reason);
    setPromiseIsHandledToTrue(deferred.promise);
    return deferred;
  }

  // https://webidl.spec.whatwg.org/#a-promise-resolved-with: always a new promise (unlike Promise.resolve, which returns
  // the value when it is a promise), as the conversion of the value returned by a callback to a promise type
  const promiseResolvedWith = (value) => new Promise_((resolve) => resolve(value));
  const promiseRejectedWith = (reason) => apply(promiseRejectFunction, Promise_, [reason]);
  const performPromiseThen = uncurryThis(promiseThen);
  const setPromiseIsHandledToTrue = (promise) => { performPromiseThen(promise, undefined, noop); };
  const uponPromise = (promise, onFulfilled, onRejected) => { performPromiseThen(performPromiseThen(promise, onFulfilled, onRejected), undefined, noop); };
  const uponFulfillment = (promise, onFulfilled) => uponPromise(promise, onFulfilled);
  const uponRejection = (promise, onRejected) => uponPromise(promise, undefined, onRejected);
  const resolvedPromise = promiseResolvedWith(undefined);
  const queueMicrotask = (callback) => { performPromiseThen(resolvedPromise, callback); };

  // https://webidl.spec.whatwg.org/#wait-for-all: the promise is fulfilled with a list of the script, not with an array
  function waitForAll(promises) {
    const result = newPromise();
    const total = promises.length;
    if (total === 0) {
      queueMicrotask(() => resolvePromise(result, createList()));
      return result.promise;
    }

    let fulfilledCount = 0;
    const values = createList();
    for (let index = 0; index < total; index++) {
      const promiseIndex = index;
      uponPromise(promises[index], (value) => {
        values[promiseIndex] = value;
        fulfilledCount++;
        if (fulfilledCount === total) resolvePromise(result, values);
      }, (reason) => rejectPromise(result, reason));
    }

    return result.promise;
  }

  // Invokes a callback function whose return type is a promise (https://webidl.spec.whatwg.org/#invoke-a-callback-function).
  // The page does not receive the promise: the callbacks that return undefined, the most frequent ones, share the same.
  function promiseCall(callback, thisArg, args) {
    try {
      const result = apply(callback, thisArg, args);
      return result === undefined ? resolvedPromise : promiseResolvedWith(result);
    } catch (error) {
      return promiseRejectedWith(error);
    }
  }

  // Runs the steps of an operation that returns a promise: the exceptions are converted to rejected promises
  function promiseOperation(steps) {
    try {
      return steps();
    } catch (error) {
      return promiseRejectedWith(error);
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WebIDL conversions (https://webidl.spec.whatwg.org/#es-type-mapping)
  // ------------------------------------------------------------------------------------------------------------------

  function convertObject(value, context) {
    if (!isObject(value)) throw new TypeError_(`${context} is not an object`);
    return value;
  }

  function convertDictionary(value, context) {
    if (value !== undefined && value !== null && !isObject(value)) throw new TypeError_(`${context} is not an object`);
    return value;
  }

  const getMember = (dictionary, key) => dictionary === undefined || dictionary === null ? undefined : dictionary[key];

  // The callback keeps its callback context (https://webidl.spec.whatwg.org/#dfn-callback-context): the incumbent settings
  // object of the conversion, which is the incumbent while it runs (e.g. the source of the messages of a bound postMessage)
  function convertCallback(value, context) {
    if (typeof value !== 'function') throw new TypeError_(`${context} is not a function`);
    return bindCallbackContext(value);
  }

  const convertUnrestrictedDouble = (value) => +value;
  const convertBoolean = (value) => !!value;
  const convertDOMString = (value) => `${value}`;

  // [EnforceRange] unsigned long long
  function convertUnsignedLongLongEnforceRange(value, context) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) throw new TypeError_(`${context} is not a finite number`);
    x = MathTrunc(x);
    if (x < 0 || x > 9007199254740991) throw new TypeError_(`${context} is outside the accepted range`);
    return x === 0 ? 0 : x;
  }

  function isSharedArrayBuffer(buffer) {
    if (sharedArrayBufferByteLength === null) return false;
    try {
      apply(sharedArrayBufferByteLength, buffer, noArguments);
      return true;
    } catch {
      return false;
    }
  }

  // The kind of an ArrayBufferView: the name of the typed array, 'DataView', or undefined
  function getViewKind(value) {
    if (!isObject(value)) return undefined;
    const name = apply(typedArrayName, value, noArguments);
    if (name !== undefined) return name;
    try {
      apply(dataViewBuffer, value, noArguments);
      return 'DataView';
    } catch {
      return undefined;
    }
  }

  const getViewBuffer = (view) => apply(getViewKind(view) === 'DataView' ? dataViewBuffer : typedArrayBuffer, view, noArguments);
  const getViewByteOffset = (view) => getViewKind(view) === 'DataView' ? (isDetachedBuffer(getViewBuffer(view)) ? 0 : apply(dataViewByteOffset, view, noArguments)) : apply(typedArrayByteOffset, view, noArguments);
  const getViewByteLength = (view) => getViewKind(view) === 'DataView' ? (isDetachedBuffer(getViewBuffer(view)) ? 0 : apply(dataViewByteLength, view, noArguments)) : apply(typedArrayByteLength, view, noArguments);

  // ArrayBufferView (not [AllowShared], not [AllowResizable])
  function convertArrayBufferView(value, context) {
    if (getViewKind(value) === undefined) throw new TypeError_(`${context} is not an ArrayBufferView`);
    const buffer = getViewBuffer(value);
    if (isSharedArrayBuffer(buffer)) throw new TypeError_(`${context} is backed by a SharedArrayBuffer`);
    if (apply(arrayBufferResizable, buffer, noArguments)) throw new TypeError_(`${context} is backed by a resizable ArrayBuffer`);
    return value;
  }

  // Creates an object of an interface without calling its constructor (the "new" objects of the algorithms)
  const createObject = (objectRealm, kind) => createRecord(ObjectCreate(objectRealm[kind].prototype), kind, objectRealm);

  // ------------------------------------------------------------------------------------------------------------------
  // ArrayBuffers
  // ------------------------------------------------------------------------------------------------------------------

  const isDetachedBuffer = (buffer) => apply(arrayBufferDetached, buffer, noArguments);
  const arrayBufferByteLengthOf = (buffer) => apply(arrayBufferByteLength, buffer, noArguments);

  // https://streams.spec.whatwg.org/#transfer-array-buffer
  function transferArrayBuffer(buffer) {
    if (isDetachedBuffer(buffer)) throw new TypeError_('The ArrayBuffer is detached');
    return apply(arrayBufferTransfer, buffer, noArguments);
  }

  const canTransferArrayBuffer = (buffer) => !isDetachedBuffer(buffer);
  // https://tc39.es/ecma262/#sec-clonearraybuffer
  function cloneArrayBuffer(buffer, byteOffset, byteLength) {
    const clone = new ArrayBuffer_(byteLength);
    copyDataBlockBytes(clone, 0, buffer, byteOffset, byteLength);
    return clone;
  }

  function copyDataBlockBytes(destination, destinationStart, source, sourceStart, count) {
    apply(typedArraySet, new Uint8Array_(destination, destinationStart, count), [new Uint8Array_(source, sourceStart, count)]);
  }

  // https://streams.spec.whatwg.org/#abstract-opdef-cloneasuint8array
  function cloneAsUint8Array(view) {
    const buffer = cloneArrayBuffer(getViewBuffer(view), getViewByteOffset(view), getViewByteLength(view));
    return new Uint8Array_(buffer);
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Queue-with-sizes (https://streams.spec.whatwg.org/#queue-with-sizes)
  // ------------------------------------------------------------------------------------------------------------------

  const isNonNegativeNumber = (value) => typeof value === 'number' && value === value && value >= 0;

  function dequeueValue(container) {
    const pair = container.queue.shift();
    container.queueTotalSize -= pair.size;
    if (container.queueTotalSize < 0) container.queueTotalSize = 0;
    return pair.value;
  }

  function enqueueValueWithSize(container, value, size) {
    if (!isNonNegativeNumber(size)) throw new RangeError_('The size of the chunk must be a non-negative number');
    if (size === Infinity) throw new RangeError_('The size of the chunk must be a finite number');
    const pair = ObjectCreate(null);
    pair.value = value;
    pair.size = size;
    container.queue.append(pair);
    container.queueTotalSize += size;
  }

  const peekQueueValue = (container) => container.queue.peek().value;

  function resetQueue(container) {
    container.queue = new List();
    container.queueTotalSize = 0;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Queuing strategies (https://streams.spec.whatwg.org/#qs)
  // ------------------------------------------------------------------------------------------------------------------

  // QueuingStrategy dictionary
  function convertQueuingStrategy(value, context) {
    convertDictionary(value, context);
    const result = ObjectCreate(null);
    const highWaterMark = getMember(value, 'highWaterMark');
    result.highWaterMark = highWaterMark === undefined ? undefined : convertUnrestrictedDouble(highWaterMark);
    const size = getMember(value, 'size');
    result.size = size === undefined ? undefined : convertCallback(size, `${context}.size`);
    return result;
  }

  // https://streams.spec.whatwg.org/#validate-and-normalize-high-water-mark
  function extractHighWaterMark(strategy, defaultHWM) {
    if (strategy.highWaterMark === undefined) return defaultHWM;
    const highWaterMark = strategy.highWaterMark;
    if (highWaterMark !== highWaterMark || highWaterMark < 0) throw new RangeError_('The highWaterMark must be a non-negative number');
    return highWaterMark;
  }

  // https://streams.spec.whatwg.org/#make-size-algorithm-from-size-function
  function extractSizeAlgorithm(strategy) {
    const size = strategy.size;
    if (size === undefined) return () => 1;
    return (chunk) => convertUnrestrictedDouble(apply(size, undefined, [chunk]));
  }

  function convertQueuingStrategyInit(value, context) {
    convertDictionary(value, context);
    const highWaterMark = getMember(value, 'highWaterMark');
    if (highWaterMark === undefined) throw new TypeError_(`${context}.highWaterMark is required`);
    return convertUnrestrictedDouble(highWaterMark);
  }

  // The size functions are created once per realm (https://streams.spec.whatwg.org/#blqs-internal-slots)
  const byteLengthSizeFunction = ({ size(chunk) { return chunk.byteLength; } }).size;
  const countSizeFunction = ({ size() { return 1; } }).size;

  class ByteLengthQueuingStrategy {
    constructor(init) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'ByteLengthQueuingStrategy': 1 argument required");
      const highWaterMark = convertQueuingStrategyInit(init, 'init');
      createRecord(this, 'ByteLengthQueuingStrategy').highWaterMark = highWaterMark;
    }

    get highWaterMark() { return thisRecord(this, 'ByteLengthQueuingStrategy').highWaterMark; }

    get size() {
      thisRecord(this, 'ByteLengthQueuingStrategy');
      return byteLengthSizeFunction;
    }
  }

  class CountQueuingStrategy {
    constructor(init) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'CountQueuingStrategy': 1 argument required");
      const highWaterMark = convertQueuingStrategyInit(init, 'init');
      createRecord(this, 'CountQueuingStrategy').highWaterMark = highWaterMark;
    }

    get highWaterMark() { return thisRecord(this, 'CountQueuingStrategy').highWaterMark; }

    get size() {
      thisRecord(this, 'CountQueuingStrategy');
      return countSizeFunction;
    }
  }

  defineInterface(ByteLengthQueuingStrategy, 'ByteLengthQueuingStrategy');
  defineInterface(CountQueuingStrategy, 'CountQueuingStrategy');

  // ------------------------------------------------------------------------------------------------------------------
  // ReadableStream (https://streams.spec.whatwg.org/#rs-class)
  // ------------------------------------------------------------------------------------------------------------------

  function convertUnderlyingSource(value) {
    const result = ObjectCreate(null);
    const autoAllocateChunkSize = getMember(value, 'autoAllocateChunkSize');
    result.autoAllocateChunkSize = autoAllocateChunkSize === undefined ? undefined : convertUnsignedLongLongEnforceRange(autoAllocateChunkSize, 'autoAllocateChunkSize');
    const cancel = getMember(value, 'cancel');
    result.cancel = cancel === undefined ? undefined : convertCallback(cancel, 'underlyingSource.cancel');
    const pull = getMember(value, 'pull');
    result.pull = pull === undefined ? undefined : convertCallback(pull, 'underlyingSource.pull');
    const start = getMember(value, 'start');
    result.start = start === undefined ? undefined : convertCallback(start, 'underlyingSource.start');
    const type = getMember(value, 'type');
    if (type === undefined) {
      result.type = undefined;
    } else {
      result.type = convertDOMString(type);
      if (result.type !== 'bytes') throw new TypeError_(`'${result.type}' is not a valid value for the type of the underlying source`);
    }

    return result;
  }

  function convertStreamPipeOptions(value) {
    convertDictionary(value, 'options');
    const result = ObjectCreate(null);
    result.preventAbort = convertBoolean(getMember(value, 'preventAbort'));
    result.preventCancel = convertBoolean(getMember(value, 'preventCancel'));
    result.preventClose = convertBoolean(getMember(value, 'preventClose'));
    const signal = getMember(value, 'signal');
    if (signal !== undefined && !isAbortSignal(signal)) throw new TypeError_('options.signal is not an AbortSignal');
    result.signal = signal;
    return result;
  }

  function isAbortSignal(value) {
    if (!isObject(value)) return false;
    try {
      apply(abortSignalAborted, value, noArguments);
      return true;
    } catch {
      return false;
    }
  }

  class ReadableStream {
    constructor(underlyingSource = undefined, strategy = undefined) {
      if (underlyingSource === undefined) underlyingSource = null;
      else convertObject(underlyingSource, 'underlyingSource');
      const strategyDict = convertQueuingStrategy(strategy, 'strategy');
      const underlyingSourceDict = convertUnderlyingSource(underlyingSource);
      const stream = createRecord(this, 'ReadableStream');
      initializeReadableStream(stream);
      if (underlyingSourceDict.type === 'bytes') {
        if (strategyDict.size !== undefined) throw new RangeError_('The strategy of a byte stream cannot have a size function');
        const highWaterMark = extractHighWaterMark(strategyDict, 0);
        setUpReadableByteStreamControllerFromUnderlyingSource(stream, underlyingSource, underlyingSourceDict, highWaterMark);
      } else {
        const sizeAlgorithm = extractSizeAlgorithm(strategyDict);
        const highWaterMark = extractHighWaterMark(strategyDict, 1);
        setUpReadableStreamDefaultControllerFromUnderlyingSource(stream, underlyingSource, underlyingSourceDict, highWaterMark, sizeAlgorithm);
      }
    }

    static from(asyncIterable) {
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'from' on 'ReadableStream': 1 argument required");
      if (!isObject(asyncIterable)) throw new TypeError_('The argument is not an async iterable');
      return readableStreamFromIterable(asyncIterable).object;
    }

    get locked() { return isReadableStreamLocked(thisRecord(this, 'ReadableStream')); }

    cancel(reason = undefined) {
      return promiseOperation(() => {
        const stream = thisRecord(this, 'ReadableStream');
        if (isReadableStreamLocked(stream)) return promiseRejectedWith(new TypeError_('Cannot cancel a locked stream'));
        return readableStreamCancel(stream, reason);
      });
    }

    getReader(options = undefined) {
      const stream = thisRecord(this, 'ReadableStream');
      convertDictionary(options, 'options');
      let mode = getMember(options, 'mode');
      if (mode !== undefined) {
        mode = convertDOMString(mode);
        if (mode !== 'byob') throw new TypeError_(`'${mode}' is not a valid reader mode`);
      }

      if (mode === undefined) return acquireReadableStreamDefaultReader(stream).object;
      return acquireReadableStreamBYOBReader(stream).object;
    }

    pipeThrough(transform, options = undefined) {
      const stream = thisRecord(this, 'ReadableStream');
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'pipeThrough' on 'ReadableStream': 1 argument required");
      convertDictionary(transform, 'transform');
      const readableValue = getMember(transform, 'readable');
      if (readableValue === undefined) throw new TypeError_('transform.readable is required');
      const readable = getRecord(readableValue, 'ReadableStream');
      if (readable === undefined) throw new TypeError_('transform.readable is not a ReadableStream');
      const writableValue = getMember(transform, 'writable');
      if (writableValue === undefined) throw new TypeError_('transform.writable is required');
      const writable = getRecord(writableValue, 'WritableStream');
      if (writable === undefined) throw new TypeError_('transform.writable is not a WritableStream');
      const pipeOptions = convertStreamPipeOptions(options);
      if (isReadableStreamLocked(stream)) throw new TypeError_('Cannot pipe a locked stream');
      if (isWritableStreamLocked(writable)) throw new TypeError_('Cannot pipe to a locked stream');
      const promise = readableStreamPipeTo(stream, writable, pipeOptions.preventClose, pipeOptions.preventAbort, pipeOptions.preventCancel, pipeOptions.signal);
      setPromiseIsHandledToTrue(promise);
      return readable.object;
    }

    pipeTo(destination, options = undefined) {
      return promiseOperation(() => {
        const stream = thisRecord(this, 'ReadableStream');
        const destinationStream = getRecord(destination, 'WritableStream');
        if (destinationStream === undefined) throw new TypeError_('The destination is not a WritableStream');
        const pipeOptions = convertStreamPipeOptions(options);
        if (isReadableStreamLocked(stream)) throw new TypeError_('Cannot pipe a locked stream');
        if (isWritableStreamLocked(destinationStream)) throw new TypeError_('Cannot pipe to a locked stream');
        return readableStreamPipeTo(stream, destinationStream, pipeOptions.preventClose, pipeOptions.preventAbort, pipeOptions.preventCancel, pipeOptions.signal);
      });
    }

    tee() {
      const stream = thisRecord(this, 'ReadableStream');
      const branches = readableStreamTee(stream, false);
      return [branches[0].object, branches[1].object];
    }

    values(options = undefined) {
      const stream = thisRecord(this, 'ReadableStream');
      convertDictionary(options, 'options');
      const preventCancel = convertBoolean(getMember(options, 'preventCancel'));
      const reader = acquireReadableStreamDefaultReader(stream);
      const iterator = createRecord(ObjectCreate(stream.realm.ReadableStreamAsyncIteratorPrototype), 'ReadableStreamAsyncIterator', stream.realm);
      iterator.reader = reader;
      iterator.preventCancel = preventCancel;
      iterator.ongoingPromise = null;
      iterator.isFinished = false;
      return iterator.object;
    }
  }

  defineInterface(ReadableStream, 'ReadableStream');
  defineProperty(ReadableStream.prototype, SymbolAsyncIterator, { __proto__: null, value: ReadableStream.prototype.values, writable: true, enumerable: false, configurable: true });

  // https://webidl.spec.whatwg.org/#es-asynchronous-iterator-prototype-object
  // The {value, done} object of a read is created in the current realm (https://webidl.spec.whatwg.org/#js-dictionary): the
  // steps that fulfill a read request give it the function of their realm (e.g. close() called through the controller of
  // another realm), as the records of the streams are shared by the realms of the agent
  const createIterResultObject = (value, done) => ({ value, done });
  const ReadableStreamAsyncIteratorPrototype = ObjectCreate(AsyncIteratorPrototype);
  const asyncIteratorMethods = {
    __proto__: null,
    next() {
      const iterator = getRecord(this, 'ReadableStreamAsyncIterator');
      if (iterator === undefined) return promiseRejectedWith(new TypeError_("Illegal invocation: 'this' is not a ReadableStream async iterator"));
      const nextSteps = () => {
        if (iterator.isFinished) return promiseResolvedWith(createIterResultObject(undefined, true));
        const nextPromise = readableStreamAsyncIteratorGetNext(iterator);
        return performPromiseThen(nextPromise, (next) => {
          iterator.ongoingPromise = null;
          if (next === endOfIteration) {
            iterator.isFinished = true;
            return createIterResultObject(undefined, true);
          }

          return createIterResultObject(next, false);
        }, (reason) => {
          iterator.ongoingPromise = null;
          iterator.isFinished = true;
          throw reason;
        });
      };

      const ongoingPromise = iterator.ongoingPromise;
      iterator.ongoingPromise = ongoingPromise !== null ? performPromiseThen(ongoingPromise, () => adopt(nextSteps()), () => adopt(nextSteps())) : nextSteps();
      return iterator.ongoingPromise;
    },
    return(value) {
      const iterator = getRecord(this, 'ReadableStreamAsyncIterator');
      if (iterator === undefined) return promiseRejectedWith(new TypeError_("Illegal invocation: 'this' is not a ReadableStream async iterator"));
      const returnSteps = () => {
        if (iterator.isFinished) return promiseResolvedWith(createIterResultObject(value, true));
        iterator.isFinished = true;
        return readableStreamAsyncIteratorReturn(iterator, value);
      };

      const ongoingPromise = iterator.ongoingPromise;
      iterator.ongoingPromise = ongoingPromise !== null ? performPromiseThen(ongoingPromise, () => adopt(returnSteps()), () => adopt(returnSteps())) : returnSteps();
      return performPromiseThen(iterator.ongoingPromise, () => createIterResultObject(value, true));
    },
  };
  defineProperty(ReadableStreamAsyncIteratorPrototype, 'next', { __proto__: null, value: asyncIteratorMethods.next, writable: true, enumerable: true, configurable: true });
  defineProperty(ReadableStreamAsyncIteratorPrototype, 'return', { __proto__: null, value: asyncIteratorMethods.return, writable: true, enumerable: true, configurable: true });
  defineProperty(ReadableStreamAsyncIteratorPrototype, SymbolToStringTag, { __proto__: null, value: 'ReadableStream AsyncIterator', writable: false, enumerable: false, configurable: true });

  const endOfIteration = ObjectCreate(null);

  // https://streams.spec.whatwg.org/#ref-for-dfn-get-the-next-iteration-result
  function readableStreamAsyncIteratorGetNext(iterator) {
    const reader = iterator.reader;
    const promise = newPromise();
    readableStreamDefaultReaderRead(reader, {
      __proto__: null,
      chunk(chunk) { resolvePromise(promise, chunk); },
      close() {
        readableStreamDefaultReaderRelease(reader);
        resolvePromise(promise, endOfIteration);
      },
      error(e) {
        readableStreamDefaultReaderRelease(reader);
        rejectPromise(promise, e);
      },
    });
    return promise.promise;
  }

  // https://streams.spec.whatwg.org/#rs-asynciterator-prototype-return
  function readableStreamAsyncIteratorReturn(iterator, arg) {
    const reader = iterator.reader;
    if (!iterator.preventCancel) {
      const result = readableStreamReaderGenericCancel(reader, arg);
      readableStreamDefaultReaderRelease(reader);
      return result;
    }

    readableStreamDefaultReaderRelease(reader);
    return promiseResolvedWith(undefined);
  }

  // https://tc39.es/ecma262/#sec-getiterator with the kind async
  function getAsyncIterator(object) {
    const method = object === undefined || object === null ? undefined : object[SymbolAsyncIterator];
    if (method === undefined || method === null) {
      const syncMethod = object === undefined || object === null ? undefined : object[SymbolIterator];
      if (syncMethod === undefined || syncMethod === null) throw new TypeError_('The object is not iterable');
      if (typeof syncMethod !== 'function') throw new TypeError_('The @@iterator method is not callable');
      const syncIterator = apply(syncMethod, object, noArguments);
      if (!isObject(syncIterator)) throw new TypeError_('The iterator is not an object');
      return createAsyncFromSyncIterator(syncIterator, syncIterator.next);
    }

    if (typeof method !== 'function') throw new TypeError_('The @@asyncIterator method is not callable');
    const iterator = apply(method, object, noArguments);
    if (!isObject(iterator)) throw new TypeError_('The async iterator is not an object');
    const record = ObjectCreate(null);
    record.iterator = iterator;
    record.nextMethod = iterator.next;
    return record;
  }

  // https://tc39.es/ecma262/#sec-createasyncfromsynciterator
  function createAsyncFromSyncIterator(syncIterator, syncNextMethod) {
    const closeSyncIterator = () => {
      try {
        const returnMethod = syncIterator.return;
        if (returnMethod !== undefined && returnMethod !== null) apply(returnMethod, syncIterator, noArguments);
      } catch {
        // The completion of the iterator closing is ignored when the original completion is a throw
      }
    };
    const continuation = (result, closeOnRejection) => {
      const done = !!result.done;
      const value = result.value;
      let valueWrapper;
      try {
        valueWrapper = promiseResolvedWith(value);
      } catch (error) {
        if (!done && closeOnRejection) closeSyncIterator();
        throw error;
      }

      return performPromiseThen(valueWrapper, (v) => createIterResultObject(v, done), (reason) => {
        if (!done && closeOnRejection) closeSyncIterator();
        throw reason;
      });
    };
    const asyncIterator = {
      __proto__: null,
      next(value) {
        return adopt(promiseOperation(() => {
          const result = arguments.length > 0 ? apply(syncNextMethod, syncIterator, [value]) : apply(syncNextMethod, syncIterator, noArguments);
          if (!isObject(result)) throw new TypeError_('The iterator result is not an object');
          return continuation(result, true);
        }));
      },
      return(value) {
        return adopt(promiseOperation(() => {
          const returnMethod = syncIterator.return;
          if (returnMethod === undefined || returnMethod === null) return promiseResolvedWith(createIterResultObject(value, true));
          const result = arguments.length > 0 ? apply(returnMethod, syncIterator, [value]) : apply(returnMethod, syncIterator, noArguments);
          if (!isObject(result)) throw new TypeError_('The iterator result is not an object');
          return continuation(result, false);
        }));
      },
    };
    const record = ObjectCreate(null);
    record.iterator = asyncIterator;
    record.nextMethod = asyncIterator.next;
    return record;
  }

  // https://streams.spec.whatwg.org/#readable-stream-from-iterable
  function readableStreamFromIterable(asyncIterable) {
    let stream;
    const iteratorRecord = getAsyncIterator(asyncIterable);
    const startAlgorithm = () => undefined;
    const pullAlgorithm = () => {
      let nextResult;
      try {
        if (typeof iteratorRecord.nextMethod !== 'function') throw new TypeError_('The next method of the iterator is not callable');
        nextResult = apply(iteratorRecord.nextMethod, iteratorRecord.iterator, noArguments);
      } catch (error) {
        return promiseRejectedWith(error);
      }

      const nextPromise = promiseResolvedWith(nextResult);
      return performPromiseThen(nextPromise, (iterResult) => {
        if (!isObject(iterResult)) throw new TypeError_('The promise returned by the iterator.next() method must fulfill with an object');
        const done = !!iterResult.done;
        if (done) {
          readableStreamDefaultControllerClose(stream.controller);
        } else {
          const value = iterResult.value;
          readableStreamDefaultControllerEnqueue(stream.controller, value);
        }
      });
    };
    const cancelAlgorithm = (reason) => {
      const iterator = iteratorRecord.iterator;
      let returnMethod;
      try {
        returnMethod = iterator.return;
        if (returnMethod !== undefined && returnMethod !== null && typeof returnMethod !== 'function') throw new TypeError_('The return method of the iterator is not callable');
      } catch (error) {
        return promiseRejectedWith(error);
      }

      if (returnMethod === undefined || returnMethod === null) return promiseResolvedWith(undefined);
      let returnResult;
      try {
        returnResult = apply(returnMethod, iterator, [reason]);
      } catch (error) {
        return promiseRejectedWith(error);
      }

      const returnPromise = promiseResolvedWith(returnResult);
      return performPromiseThen(returnPromise, (iterResult) => {
        if (!isObject(iterResult)) throw new TypeError_('The promise returned by the iterator.return() method must fulfill with an object');
        return undefined;
      });
    };
    stream = createReadableStream(realm, startAlgorithm, pullAlgorithm, cancelAlgorithm, 0);
    return stream;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Readers (https://streams.spec.whatwg.org/#default-reader-class)
  // ------------------------------------------------------------------------------------------------------------------

  class ReadableStreamDefaultReader {
    constructor(stream) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'ReadableStreamDefaultReader': 1 argument required");
      const streamRecord = getRecord(stream, 'ReadableStream');
      if (streamRecord === undefined) throw new TypeError_('The argument is not a ReadableStream');
      setUpReadableStreamDefaultReader(createRecord(this, 'ReadableStreamDefaultReader'), streamRecord);
    }

    get closed() {
      return promiseOperation(() => thisRecord(this, 'ReadableStreamDefaultReader').closedPromise.promise);
    }

    cancel(reason = undefined) {
      return promiseOperation(() => {
        const reader = thisRecord(this, 'ReadableStreamDefaultReader');
        if (reader.stream === undefined) return promiseRejectedWith(new TypeError_('The reader is released'));
        return readableStreamReaderGenericCancel(reader, reason);
      });
    }

    read() {
      return promiseOperation(() => {
        const reader = thisRecord(this, 'ReadableStreamDefaultReader');
        if (reader.stream === undefined) return promiseRejectedWith(new TypeError_('The reader is released'));
        const promise = newPromise();
        readableStreamDefaultReaderRead(reader, {
          __proto__: null,
          chunk(chunk, create = createIterResultObject) { resolvePromise(promise, create(chunk, false)); },
          close(create = createIterResultObject) { resolvePromise(promise, create(undefined, true)); },
          error(e) { rejectPromise(promise, e); },
        });
        return promise.promise;
      });
    }

    releaseLock() {
      const reader = thisRecord(this, 'ReadableStreamDefaultReader');
      if (reader.stream === undefined) return;
      readableStreamDefaultReaderRelease(reader);
    }
  }

  class ReadableStreamBYOBReader {
    constructor(stream) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'ReadableStreamBYOBReader': 1 argument required");
      const streamRecord = getRecord(stream, 'ReadableStream');
      if (streamRecord === undefined) throw new TypeError_('The argument is not a ReadableStream');
      setUpReadableStreamBYOBReader(createRecord(this, 'ReadableStreamBYOBReader'), streamRecord);
    }

    get closed() {
      return promiseOperation(() => thisRecord(this, 'ReadableStreamBYOBReader').closedPromise.promise);
    }

    cancel(reason = undefined) {
      return promiseOperation(() => {
        const reader = thisRecord(this, 'ReadableStreamBYOBReader');
        if (reader.stream === undefined) return promiseRejectedWith(new TypeError_('The reader is released'));
        return readableStreamReaderGenericCancel(reader, reason);
      });
    }

    read(view, options = undefined) {
      return promiseOperation(() => {
        const reader = thisRecord(this, 'ReadableStreamBYOBReader');
        if (arguments.length < 1) throw new TypeError_("Failed to execute 'read' on 'ReadableStreamBYOBReader': 1 argument required");
        convertArrayBufferView(view, 'view');
        convertDictionary(options, 'options');
        const minValue = getMember(options, 'min');
        const min = minValue === undefined ? 1 : convertUnsignedLongLongEnforceRange(minValue, 'options.min');
        const buffer = getViewBuffer(view);
        if (getViewByteLength(view) === 0) throw new TypeError_('The view must have a non-zero byteLength');
        if (arrayBufferByteLengthOf(buffer) === 0) {
          if (isDetachedBuffer(buffer)) throw new TypeError_("The view's buffer has been detached");
          throw new TypeError_("The view's buffer must have a non-zero byteLength");
        }

        if (isDetachedBuffer(buffer)) throw new TypeError_("The view's buffer has been detached");
        if (min === 0) throw new TypeError_('options.min must be greater than 0');
        const kind = getViewKind(view);
        if (kind !== 'DataView') {
          if (min > apply(typedArrayLength, view, noArguments)) throw new RangeError_('options.min must be less than or equal to the length of the view');
        } else if (min > getViewByteLength(view)) {
          throw new RangeError_('options.min must be less than or equal to the byteLength of the view');
        }

        if (reader.stream === undefined) return promiseRejectedWith(new TypeError_('The reader is released'));
        const promise = newPromise();
        readableStreamBYOBReaderRead(reader, view, min, {
          __proto__: null,
          chunk(chunk, create = createIterResultObject) { resolvePromise(promise, create(chunk, false)); },
          close(chunk, create = createIterResultObject) { resolvePromise(promise, create(chunk, true)); },
          error(e) { rejectPromise(promise, e); },
        });
        return promise.promise;
      });
    }

    releaseLock() {
      const reader = thisRecord(this, 'ReadableStreamBYOBReader');
      if (reader.stream === undefined) return;
      readableStreamBYOBReaderRelease(reader);
    }
  }

  defineInterface(ReadableStreamDefaultReader, 'ReadableStreamDefaultReader');
  defineInterface(ReadableStreamBYOBReader, 'ReadableStreamBYOBReader', { read: 1 });

  function acquireReadableStreamDefaultReader(stream) {
    const reader = createObject(stream.realm, 'ReadableStreamDefaultReader');
    setUpReadableStreamDefaultReader(reader, stream);
    return reader;
  }

  function acquireReadableStreamBYOBReader(stream) {
    const reader = createObject(stream.realm, 'ReadableStreamBYOBReader');
    setUpReadableStreamBYOBReader(reader, stream);
    return reader;
  }

  function readableStreamReaderGenericCancel(reader, reason) {
    return readableStreamCancel(reader.stream, reason);
  }

  function readableStreamReaderGenericInitialize(reader, stream) {
    reader.stream = stream;
    stream.reader = reader;
    if (stream.state === 'readable') {
      reader.closedPromise = newPromise();
    } else if (stream.state === 'closed') {
      reader.closedPromise = resolvedDeferred(undefined);
    } else {
      reader.closedPromise = rejectedDeferred(stream.storedError);
    }
  }

  function readableStreamReaderGenericRelease(reader) {
    const stream = reader.stream;
    if (stream.state === 'readable') {
      rejectPromise(reader.closedPromise, new TypeError_('The reader was released'));
    } else {
      reader.closedPromise = rejectedDeferred(new TypeError_('The reader was released'));
    }

    setPromiseIsHandledToTrue(reader.closedPromise.promise);
    stream.controller.releaseSteps();
    stream.reader = undefined;
    reader.stream = undefined;
  }

  function readableStreamDefaultReaderRelease(reader) {
    readableStreamReaderGenericRelease(reader);
    readableStreamDefaultReaderErrorReadRequests(reader, new TypeError_('The reader was released'));
  }

  function readableStreamDefaultReaderErrorReadRequests(reader, e) {
    const readRequests = reader.readRequests;
    reader.readRequests = new List();
    const requests = readRequests.toArray();
    for (let i = 0; i < requests.length; i++) requests[i].error(e);
  }

  function readableStreamBYOBReaderRelease(reader) {
    readableStreamReaderGenericRelease(reader);
    readableStreamBYOBReaderErrorReadIntoRequests(reader, new TypeError_('The reader was released'));
  }

  function readableStreamBYOBReaderErrorReadIntoRequests(reader, e) {
    const readIntoRequests = reader.readIntoRequests;
    reader.readIntoRequests = new List();
    const requests = readIntoRequests.toArray();
    for (let i = 0; i < requests.length; i++) requests[i].error(e);
  }

  function readableStreamDefaultReaderRead(reader, readRequest) {
    const stream = reader.stream;
    stream.disturbed = true;
    if (stream.state === 'closed') {
      readRequest.close(createIterResultObject);
    } else if (stream.state === 'errored') {
      readRequest.error(stream.storedError);
    } else {
      stream.controller.pullSteps(readRequest);
    }
  }

  function readableStreamBYOBReaderRead(reader, view, min, readIntoRequest) {
    const stream = reader.stream;
    stream.disturbed = true;
    if (stream.state === 'errored') {
      readIntoRequest.error(stream.storedError);
    } else {
      readableByteStreamControllerPullInto(stream.controller, view, min, readIntoRequest);
    }
  }

  function setUpReadableStreamDefaultReader(reader, stream) {
    if (isReadableStreamLocked(stream)) throw new TypeError_('The stream is locked');
    readableStreamReaderGenericInitialize(reader, stream);
    reader.readRequests = new List();
  }

  function setUpReadableStreamBYOBReader(reader, stream) {
    if (isReadableStreamLocked(stream)) throw new TypeError_('The stream is locked');
    if (stream.controller.kind !== 'ReadableByteStreamController') throw new TypeError_('A BYOB reader requires a readable byte stream');
    readableStreamReaderGenericInitialize(reader, stream);
    reader.readIntoRequests = new List();
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Readable stream abstract operations (https://streams.spec.whatwg.org/#rs-abstract-ops)
  // ------------------------------------------------------------------------------------------------------------------

  function createReadableStream(objectRealm, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark = 1, sizeAlgorithm = () => 1) {
    const stream = createObject(objectRealm, 'ReadableStream');
    initializeReadableStream(stream);
    const controller = createObject(objectRealm, 'ReadableStreamDefaultController');
    setUpReadableStreamDefaultController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark, sizeAlgorithm);
    return stream;
  }

  function createReadableByteStream(objectRealm, startAlgorithm, pullAlgorithm, cancelAlgorithm) {
    const stream = createObject(objectRealm, 'ReadableStream');
    initializeReadableStream(stream);
    const controller = createObject(objectRealm, 'ReadableByteStreamController');
    setUpReadableByteStreamController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, 0, undefined);
    return stream;
  }

  function initializeReadableStream(stream) {
    stream.state = 'readable';
    stream.reader = undefined;
    stream.storedError = undefined;
    stream.disturbed = false;
    stream.controller = undefined;
    stream.settledSteps = undefined;
  }

  // Runs the steps of the body whose stream is closed or errored (see fetchSupport.onSettled)
  function runSettledSteps(stream) {
    const steps = stream.settledSteps;
    if (steps === undefined) return;
    stream.settledSteps = undefined;
    steps();
  }

  const isReadableStreamLocked = (stream) => stream.reader !== undefined;

  function readableStreamCancel(stream, reason) {
    if (stream.webTransportReceive !== undefined && stream.state === 'readable') stream.webTransportReceive.bytesReadAtCancel = webTransportBytesRead(stream);
    stream.disturbed = true;
    if (stream.state === 'closed') return promiseResolvedWith(undefined);
    if (stream.state === 'errored') return promiseRejectedWith(stream.storedError);
    readableStreamClose(stream);
    const reader = stream.reader;
    if (reader !== undefined && reader.kind === 'ReadableStreamBYOBReader') {
      const readIntoRequests = reader.readIntoRequests;
      reader.readIntoRequests = new List();
      const requests = readIntoRequests.toArray();
      for (let i = 0; i < requests.length; i++) requests[i].close(undefined, createIterResultObject);
    }

    const sourceCancelPromise = stream.controller.cancelSteps(reason);
    return performPromiseThen(sourceCancelPromise, noop);
  }

  function readableStreamClose(stream) {
    stream.state = 'closed';
    runSettledSteps(stream);
    const reader = stream.reader;
    if (reader === undefined) return;
    resolvePromise(reader.closedPromise, undefined);
    if (reader.kind === 'ReadableStreamDefaultReader') {
      const readRequests = reader.readRequests;
      reader.readRequests = new List();
      const requests = readRequests.toArray();
      for (let i = 0; i < requests.length; i++) requests[i].close(createIterResultObject);
    }
  }

  function readableStreamError(stream, e) {
    stream.state = 'errored';
    stream.storedError = e;
    runSettledSteps(stream);
    const reader = stream.reader;
    if (reader === undefined) return;
    rejectPromise(reader.closedPromise, e);
    setPromiseIsHandledToTrue(reader.closedPromise.promise);
    if (reader.kind === 'ReadableStreamDefaultReader') {
      readableStreamDefaultReaderErrorReadRequests(reader, e);
    } else {
      readableStreamBYOBReaderErrorReadIntoRequests(reader, e);
    }
  }

  const readableStreamAddReadRequest = (stream, readRequest) => stream.reader.readRequests.append(readRequest);
  const readableStreamAddReadIntoRequest = (stream, readIntoRequest) => stream.reader.readIntoRequests.append(readIntoRequest);

  function readableStreamFulfillReadRequest(stream, chunk, done) {
    const readRequest = stream.reader.readRequests.shift();
    if (done) readRequest.close(createIterResultObject);
    else readRequest.chunk(chunk, createIterResultObject);
  }

  function readableStreamFulfillReadIntoRequest(stream, chunk, done) {
    const readIntoRequest = stream.reader.readIntoRequests.shift();
    if (done) readIntoRequest.close(chunk, createIterResultObject);
    else readIntoRequest.chunk(chunk, createIterResultObject);
  }

  const readableStreamGetNumReadRequests = (stream) => stream.reader.readRequests.size;
  const readableStreamGetNumReadIntoRequests = (stream) => stream.reader.readIntoRequests.size;
  const readableStreamHasBYOBReader = (stream) => stream.reader !== undefined && stream.reader.kind === 'ReadableStreamBYOBReader';
  const readableStreamHasDefaultReader = (stream) => stream.reader !== undefined && stream.reader.kind === 'ReadableStreamDefaultReader';

  // https://streams.spec.whatwg.org/#readable-stream-tee
  function readableStreamTee(stream, cloneForBranch2) {
    if (stream.controller.kind === 'ReadableByteStreamController') return readableByteStreamTee(stream);
    return readableStreamDefaultTee(stream, cloneForBranch2);
  }

  function readableStreamDefaultTee(stream, cloneForBranch2) {
    const reader = acquireReadableStreamDefaultReader(stream);
    let reading = false;
    let readAgain = false;
    let canceled1 = false;
    let canceled2 = false;
    let reason1;
    let reason2;
    let branch1;
    let branch2;
    const cancelPromise = newPromise();
    const pullAlgorithm = () => {
      if (reading) {
        readAgain = true;
        return promiseResolvedWith(undefined);
      }

      reading = true;
      readableStreamDefaultReaderRead(reader, {
        __proto__: null,
        chunk(chunk) {
          queueMicrotask(() => {
            readAgain = false;
            const chunk1 = chunk;
            let chunk2 = chunk;
            if (!canceled2 && cloneForBranch2) {
              try {
                chunk2 = hooks.structuredClone(chunk2);
              } catch (error) {
                readableStreamDefaultControllerError(branch1.controller, error);
                readableStreamDefaultControllerError(branch2.controller, error);
                resolvePromise(cancelPromise, adopt(readableStreamCancel(stream, error)));
                return;
              }
            }

            if (!canceled1) readableStreamDefaultControllerEnqueue(branch1.controller, chunk1);
            if (!canceled2) readableStreamDefaultControllerEnqueue(branch2.controller, chunk2);
            reading = false;
            if (readAgain) pullAlgorithm();
          });
        },
        close() {
          reading = false;
          if (!canceled1) readableStreamDefaultControllerClose(branch1.controller);
          if (!canceled2) readableStreamDefaultControllerClose(branch2.controller);
          if (!canceled1 || !canceled2) resolvePromise(cancelPromise, undefined);
        },
        error() {
          reading = false;
        },
      });
      return promiseResolvedWith(undefined);
    };
    const cancel1Algorithm = (reason) => {
      canceled1 = true;
      reason1 = reason;
      if (canceled2) {
        const cancelResult = readableStreamCancel(stream, [reason1, reason2]);
        resolvePromise(cancelPromise, adopt(cancelResult));
      }

      return cancelPromise.promise;
    };
    const cancel2Algorithm = (reason) => {
      canceled2 = true;
      reason2 = reason;
      if (canceled1) {
        const cancelResult = readableStreamCancel(stream, [reason1, reason2]);
        resolvePromise(cancelPromise, adopt(cancelResult));
      }

      return cancelPromise.promise;
    };
    const startAlgorithm = () => undefined;
    branch1 = createReadableStream(stream.realm, startAlgorithm, pullAlgorithm, cancel1Algorithm);
    branch2 = createReadableStream(stream.realm, startAlgorithm, pullAlgorithm, cancel2Algorithm);
    uponRejection(reader.closedPromise.promise, (r) => {
      readableStreamDefaultControllerError(branch1.controller, r);
      readableStreamDefaultControllerError(branch2.controller, r);
      if (!canceled1 || !canceled2) resolvePromise(cancelPromise, undefined);
    });
    return [branch1, branch2];
  }

  function readableByteStreamTee(stream) {
    let reader = acquireReadableStreamDefaultReader(stream);
    let reading = false;
    let readAgainForBranch1 = false;
    let readAgainForBranch2 = false;
    let canceled1 = false;
    let canceled2 = false;
    let reason1;
    let reason2;
    let branch1;
    let branch2;
    const cancelPromise = newPromise();
    const forwardReaderError = (thisReader) => {
      uponRejection(thisReader.closedPromise.promise, (r) => {
        if (thisReader !== reader) return;
        readableByteStreamControllerError(branch1.controller, r);
        readableByteStreamControllerError(branch2.controller, r);
        if (!canceled1 || !canceled2) resolvePromise(cancelPromise, undefined);
      });
    };
    const pullWithDefaultReader = () => {
      if (reader.kind === 'ReadableStreamBYOBReader') {
        readableStreamBYOBReaderRelease(reader);
        reader = acquireReadableStreamDefaultReader(stream);
        forwardReaderError(reader);
      }

      readableStreamDefaultReaderRead(reader, {
        __proto__: null,
        chunk(chunk) {
          queueMicrotask(() => {
            readAgainForBranch1 = false;
            readAgainForBranch2 = false;
            const chunk1 = chunk;
            let chunk2 = chunk;
            if (!canceled1 && !canceled2) {
              try {
                chunk2 = cloneAsUint8Array(chunk);
              } catch (error) {
                readableByteStreamControllerError(branch1.controller, error);
                readableByteStreamControllerError(branch2.controller, error);
                resolvePromise(cancelPromise, adopt(readableStreamCancel(stream, error)));
                return;
              }
            }

            if (!canceled1) readableByteStreamControllerEnqueue(branch1.controller, chunk1);
            if (!canceled2) readableByteStreamControllerEnqueue(branch2.controller, chunk2);
            reading = false;
            if (readAgainForBranch1) pull1Algorithm();
            else if (readAgainForBranch2) pull2Algorithm();
          });
        },
        close() {
          reading = false;
          if (!canceled1) readableByteStreamControllerClose(branch1.controller);
          if (!canceled2) readableByteStreamControllerClose(branch2.controller);
          if (branch1.controller.pendingPullIntos.size > 0) readableByteStreamControllerRespond(branch1.controller, 0);
          if (branch2.controller.pendingPullIntos.size > 0) readableByteStreamControllerRespond(branch2.controller, 0);
          if (!canceled1 || !canceled2) resolvePromise(cancelPromise, undefined);
        },
        error() {
          reading = false;
        },
      });
    };
    const pullWithBYOBReader = (view, forBranch2) => {
      if (reader.kind === 'ReadableStreamDefaultReader') {
        readableStreamDefaultReaderRelease(reader);
        reader = acquireReadableStreamBYOBReader(stream);
        forwardReaderError(reader);
      }

      const byobBranch = forBranch2 ? branch2 : branch1;
      const otherBranch = forBranch2 ? branch1 : branch2;
      readableStreamBYOBReaderRead(reader, view, 1, {
        __proto__: null,
        chunk(chunk) {
          queueMicrotask(() => {
            readAgainForBranch1 = false;
            readAgainForBranch2 = false;
            const byobCanceled = forBranch2 ? canceled2 : canceled1;
            const otherCanceled = forBranch2 ? canceled1 : canceled2;
            if (!otherCanceled) {
              let clonedChunk;
              try {
                clonedChunk = cloneAsUint8Array(chunk);
              } catch (error) {
                readableByteStreamControllerError(byobBranch.controller, error);
                readableByteStreamControllerError(otherBranch.controller, error);
                resolvePromise(cancelPromise, adopt(readableStreamCancel(stream, error)));
                return;
              }

              if (!byobCanceled) readableByteStreamControllerRespondWithNewView(byobBranch.controller, chunk);
              readableByteStreamControllerEnqueue(otherBranch.controller, clonedChunk);
            } else if (!byobCanceled) {
              readableByteStreamControllerRespondWithNewView(byobBranch.controller, chunk);
            }

            reading = false;
            if (readAgainForBranch1) pull1Algorithm();
            else if (readAgainForBranch2) pull2Algorithm();
          });
        },
        close(chunk) {
          reading = false;
          const byobCanceled = forBranch2 ? canceled2 : canceled1;
          const otherCanceled = forBranch2 ? canceled1 : canceled2;
          if (!byobCanceled) readableByteStreamControllerClose(byobBranch.controller);
          if (!otherCanceled) readableByteStreamControllerClose(otherBranch.controller);
          if (chunk !== undefined) {
            if (!byobCanceled) readableByteStreamControllerRespondWithNewView(byobBranch.controller, chunk);
            if (!otherCanceled && otherBranch.controller.pendingPullIntos.size > 0) readableByteStreamControllerRespond(otherBranch.controller, 0);
          }

          if (!byobCanceled || !otherCanceled) resolvePromise(cancelPromise, undefined);
        },
        error() {
          reading = false;
        },
      });
    };
    const pull1Algorithm = () => {
      if (reading) {
        readAgainForBranch1 = true;
        return promiseResolvedWith(undefined);
      }

      reading = true;
      const byobRequest = readableByteStreamControllerGetBYOBRequest(branch1.controller);
      if (byobRequest === null) pullWithDefaultReader();
      else pullWithBYOBReader(byobRequest.view, false);
      return promiseResolvedWith(undefined);
    };
    const pull2Algorithm = () => {
      if (reading) {
        readAgainForBranch2 = true;
        return promiseResolvedWith(undefined);
      }

      reading = true;
      const byobRequest = readableByteStreamControllerGetBYOBRequest(branch2.controller);
      if (byobRequest === null) pullWithDefaultReader();
      else pullWithBYOBReader(byobRequest.view, true);
      return promiseResolvedWith(undefined);
    };
    const cancel1Algorithm = (reason) => {
      canceled1 = true;
      reason1 = reason;
      if (canceled2) {
        const cancelResult = readableStreamCancel(stream, [reason1, reason2]);
        resolvePromise(cancelPromise, adopt(cancelResult));
      }

      return cancelPromise.promise;
    };
    const cancel2Algorithm = (reason) => {
      canceled2 = true;
      reason2 = reason;
      if (canceled1) {
        const cancelResult = readableStreamCancel(stream, [reason1, reason2]);
        resolvePromise(cancelPromise, adopt(cancelResult));
      }

      return cancelPromise.promise;
    };
    const startAlgorithm = () => undefined;
    branch1 = createReadableByteStream(stream.realm, startAlgorithm, pull1Algorithm, cancel1Algorithm);
    branch2 = createReadableByteStream(stream.realm, startAlgorithm, pull2Algorithm, cancel2Algorithm);
    forwardReaderError(reader);
    return [branch1, branch2];
  }

  // https://streams.spec.whatwg.org/#readable-stream-pipe-to
  // eagerRead: the first chunk is read synchronously when the destination has no backpressure (as the pipe of Chromium),
  // instead of in a reaction to its ready promise. The transfer steps of the streams use it, so that the read request
  // of the pipe is the one that makes the source pull (https://github.com/web-platform-tests/wpt/blob/master/streams/transferable/readable-stream.html).
  function readableStreamPipeTo(source, dest, preventClose, preventAbort, preventCancel, signal, eagerRead = false) {
    const reader = acquireReadableStreamDefaultReader(source);
    const writer = acquireWritableStreamDefaultWriter(dest);
    source.disturbed = true;
    let shuttingDown = false;
    let currentWrite = promiseResolvedWith(undefined);
    const promise = newPromise();
    let removeAbortAlgorithm;

    const finalize = (isError, error) => {
      writableStreamDefaultWriterRelease(writer);
      readableStreamDefaultReaderRelease(reader);
      if (removeAbortAlgorithm !== undefined) removeAbortAlgorithm();
      if (isError) rejectPromise(promise, error);
      else resolvePromise(promise, undefined);
    };
    const waitForWritesToFinish = () => {
      const oldCurrentWrite = currentWrite;
      return performPromiseThen(currentWrite, () => (oldCurrentWrite !== currentWrite ? adopt(waitForWritesToFinish()) : undefined));
    };
    const shutdownWithAnAction = (action, originalIsError, originalError) => {
      if (shuttingDown) return;
      shuttingDown = true;
      const doTheRest = () => {
        uponPromise(action(), () => finalize(originalIsError, originalError), (newError) => finalize(true, newError));
      };
      if (dest.state === 'writable' && !writableStreamCloseQueuedOrInFlight(dest)) uponFulfillment(waitForWritesToFinish(), doTheRest);
      else doTheRest();
    };
    const shutdown = (isError, error) => {
      if (shuttingDown) return;
      shuttingDown = true;
      if (dest.state === 'writable' && !writableStreamCloseQueuedOrInFlight(dest)) uponFulfillment(waitForWritesToFinish(), () => finalize(isError, error));
      else finalize(isError, error);
    };

    if (signal !== undefined) {
      const abortAlgorithm = () => {
        const error = apply(abortSignalReason, signal, noArguments);
        const actions = createList();
        if (!preventAbort) {
          actions[actions.length] = () => (dest.state === 'writable' ? writableStreamAbort(dest, error) : promiseResolvedWith(undefined));
        }

        if (!preventCancel) {
          actions[actions.length] = () => (source.state === 'readable' ? readableStreamCancel(source, error) : promiseResolvedWith(undefined));
        }

        shutdownWithAnAction(() => {
          const promises = createList();
          for (let i = 0; i < actions.length; i++) promises[i] = actions[i]();
          return waitForAll(promises);
        }, true, error);
      };
      if (apply(abortSignalAborted, signal, noArguments)) {
        abortAlgorithm();
        return promise.promise;
      }

      removeAbortAlgorithm = addAbortAlgorithm(signal, abortAlgorithm);
    }

    const pipeStep = () => {
      if (shuttingDown) return promiseResolvedWith(true);
      if (eagerRead) {
        eagerRead = false;
        if (dest.state === 'writable' && !dest.backpressure) return readStep();
      }

      return performPromiseThen(writer.readyPromise.promise, readStepWhenReady);
    };
    const readStep = () => {
      const read = newPromise();
      readableStreamDefaultReaderRead(reader, {
        __proto__: null,
        chunk(chunk) {
          // The chunk steps run synchronously when enqueue() fulfills the read request: the write is done in a microtask, so
          // that enqueue() does not call the write algorithm of the destination synchronously
          currentWrite = performPromiseThen(resolvedPromise, () => adopt(performPromiseThen(writableStreamDefaultWriterWrite(writer, chunk), undefined, noop)));
          resolvePromise(read, false);
        },
        close() { resolvePromise(read, true); },
        error(e) { rejectPromise(read, e); },
      });
      return read.promise;
    };
    const readStepWhenReady = () => adopt(readStep());
    const pipeLoop = () => {
      const loop = newPromise();
      const fail = (e) => rejectPromise(loop, e);
      const next = (done) => {
        if (done) resolvePromise(loop, undefined);
        else performPromiseThen(pipeStep(), next, fail);
      };
      next(false);
      return loop.promise;
    };

    // Errors must be propagated forward
    if (source.state === 'errored') {
      if (!preventAbort) shutdownWithAnAction(() => writableStreamAbort(dest, source.storedError), true, source.storedError);
      else shutdown(true, source.storedError);
    } else {
      uponRejection(reader.closedPromise.promise, (storedError) => {
        if (!preventAbort) shutdownWithAnAction(() => writableStreamAbort(dest, storedError), true, storedError);
        else shutdown(true, storedError);
      });
    }

    // Errors must be propagated backward
    if (dest.state === 'errored') {
      if (!preventCancel) shutdownWithAnAction(() => readableStreamCancel(source, dest.storedError), true, dest.storedError);
      else shutdown(true, dest.storedError);
    } else {
      uponRejection(writer.closedPromise.promise, (storedError) => {
        if (!preventCancel) shutdownWithAnAction(() => readableStreamCancel(source, storedError), true, storedError);
        else shutdown(true, storedError);
      });
    }

    // Closing must be propagated forward
    if (source.state === 'closed') {
      if (!preventClose) shutdownWithAnAction(() => writableStreamDefaultWriterCloseWithErrorPropagation(writer));
      else shutdown();
    } else {
      uponFulfillment(reader.closedPromise.promise, () => {
        if (!preventClose) shutdownWithAnAction(() => writableStreamDefaultWriterCloseWithErrorPropagation(writer));
        else shutdown();
      });
    }

    // Closing must be propagated backward
    if (writableStreamCloseQueuedOrInFlight(dest) || dest.state === 'closed') {
      const destClosed = new TypeError_('The destination writable stream closed before all data could be piped to it');
      if (!preventCancel) shutdownWithAnAction(() => readableStreamCancel(source, destClosed), true, destClosed);
      else shutdown(true, destClosed);
    }

    setPromiseIsHandledToTrue(pipeLoop());
    return promise.promise;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // ReadableStreamDefaultController (https://streams.spec.whatwg.org/#rs-default-controller-class)
  // ------------------------------------------------------------------------------------------------------------------

  class ReadableStreamDefaultController {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get desiredSize() { return readableStreamDefaultControllerGetDesiredSize(thisRecord(this, 'ReadableStreamDefaultController')); }

    close() {
      const controller = thisRecord(this, 'ReadableStreamDefaultController');
      if (!readableStreamDefaultControllerCanCloseOrEnqueue(controller)) throw new TypeError_('The stream is not in a state that permits close');
      readableStreamDefaultControllerClose(controller);
    }

    enqueue(chunk = undefined) {
      const controller = thisRecord(this, 'ReadableStreamDefaultController');
      if (!readableStreamDefaultControllerCanCloseOrEnqueue(controller)) throw new TypeError_('The stream is not in a state that permits enqueue');
      readableStreamDefaultControllerEnqueue(controller, chunk);
    }

    error(e = undefined) {
      readableStreamDefaultControllerError(thisRecord(this, 'ReadableStreamDefaultController'), e);
    }
  }

  defineInterface(ReadableStreamDefaultController, 'ReadableStreamDefaultController');

  function readableStreamDefaultControllerCallPullIfNeeded(controller) {
    if (!readableStreamDefaultControllerShouldCallPull(controller)) return;
    if (controller.pulling) {
      controller.pullAgain = true;
      return;
    }

    controller.pulling = true;
    if (controller.onPull !== undefined) controller.onPull();
    const pullPromise = controller.pullAlgorithm();
    uponPromise(pullPromise, () => {
      controller.pulling = false;
      if (controller.pullAgain) {
        controller.pullAgain = false;
        readableStreamDefaultControllerCallPullIfNeeded(controller);
      }
    }, (e) => readableStreamDefaultControllerError(controller, e));
  }

  function readableStreamDefaultControllerShouldCallPull(controller) {
    const stream = controller.stream;
    if (!readableStreamDefaultControllerCanCloseOrEnqueue(controller)) return false;
    if (!controller.started) return false;
    if (isReadableStreamLocked(stream) && readableStreamGetNumReadRequests(stream) > 0) return true;
    return readableStreamDefaultControllerGetDesiredSize(controller) > 0;
  }

  function readableStreamDefaultControllerClearAlgorithms(controller) {
    controller.pullAlgorithm = undefined;
    controller.cancelAlgorithm = undefined;
    controller.strategySizeAlgorithm = undefined;
  }

  function readableStreamDefaultControllerClose(controller) {
    if (!readableStreamDefaultControllerCanCloseOrEnqueue(controller)) return;
    const stream = controller.stream;
    controller.closeRequested = true;
    if (controller.queue.size === 0) {
      readableStreamDefaultControllerClearAlgorithms(controller);
      readableStreamClose(stream);
    }
  }

  function readableStreamDefaultControllerEnqueue(controller, chunk) {
    if (!readableStreamDefaultControllerCanCloseOrEnqueue(controller)) return;
    const stream = controller.stream;
    if (isReadableStreamLocked(stream) && readableStreamGetNumReadRequests(stream) > 0) {
      readableStreamFulfillReadRequest(stream, chunk, false);
    } else {
      let chunkSize;
      try {
        chunkSize = controller.strategySizeAlgorithm(chunk);
      } catch (error) {
        readableStreamDefaultControllerError(controller, error);
        throw error;
      }

      try {
        enqueueValueWithSize(controller, chunk, chunkSize);
      } catch (error) {
        readableStreamDefaultControllerError(controller, error);
        throw error;
      }
    }

    readableStreamDefaultControllerCallPullIfNeeded(controller);
  }

  function readableStreamDefaultControllerError(controller, e) {
    const stream = controller.stream;
    if (stream.state !== 'readable') return;
    resetQueue(controller);
    readableStreamDefaultControllerClearAlgorithms(controller);
    readableStreamError(stream, e);
  }

  function readableStreamDefaultControllerGetDesiredSize(controller) {
    const state = controller.stream.state;
    if (state === 'errored') return null;
    if (state === 'closed') return 0;
    return controller.strategyHWM - controller.queueTotalSize;
  }

  const readableStreamDefaultControllerHasBackpressure = (controller) => !readableStreamDefaultControllerShouldCallPull(controller);
  const readableStreamDefaultControllerCanCloseOrEnqueue = (controller) => !controller.closeRequested && controller.stream.state === 'readable';

  function setUpReadableStreamDefaultController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark, sizeAlgorithm) {
    controller.stream = stream;
    resetQueue(controller);
    controller.started = false;
    controller.closeRequested = false;
    controller.pullAgain = false;
    controller.pulling = false;
    controller.onPull = undefined;
    controller.strategySizeAlgorithm = sizeAlgorithm;
    controller.strategyHWM = highWaterMark;
    controller.pullAlgorithm = pullAlgorithm;
    controller.cancelAlgorithm = cancelAlgorithm;
    controller.cancelSteps = (reason) => {
      resetQueue(controller);
      const result = controller.cancelAlgorithm(reason);
      readableStreamDefaultControllerClearAlgorithms(controller);
      return result;
    };
    controller.pullSteps = (readRequest) => {
      if (controller.queue.size > 0) {
        const chunk = dequeueValue(controller);
        if (controller.closeRequested && controller.queue.size === 0) {
          readableStreamDefaultControllerClearAlgorithms(controller);
          readableStreamClose(stream);
        } else {
          readableStreamDefaultControllerCallPullIfNeeded(controller);
        }

        readRequest.chunk(chunk, createIterResultObject);
      } else {
        readableStreamAddReadRequest(stream, readRequest);
        readableStreamDefaultControllerCallPullIfNeeded(controller);
      }
    };
    controller.releaseSteps = noop;
    stream.controller = controller;
    const startResult = startAlgorithm();
    uponPromise(promiseResolvedWith(startResult), () => {
      controller.started = true;
      readableStreamDefaultControllerCallPullIfNeeded(controller);
    }, (r) => readableStreamDefaultControllerError(controller, r));
  }

  function setUpReadableStreamDefaultControllerFromUnderlyingSource(stream, underlyingSource, underlyingSourceDict, highWaterMark, sizeAlgorithm) {
    const controller = createObject(stream.realm, 'ReadableStreamDefaultController');
    let startAlgorithm = () => undefined;
    let pullAlgorithm = () => promiseResolvedWith(undefined);
    let cancelAlgorithm = () => promiseResolvedWith(undefined);
    const { start, pull, cancel } = underlyingSourceDict;
    if (start !== undefined) startAlgorithm = () => apply(start, underlyingSource, [controller.object]);
    if (pull !== undefined) pullAlgorithm = () => promiseCall(pull, underlyingSource, [controller.object]);
    if (cancel !== undefined) cancelAlgorithm = (reason) => promiseCall(cancel, underlyingSource, [reason]);
    setUpReadableStreamDefaultController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark, sizeAlgorithm);
  }

  // ------------------------------------------------------------------------------------------------------------------
  // ReadableByteStreamController (https://streams.spec.whatwg.org/#rbs-controller-class)
  // ------------------------------------------------------------------------------------------------------------------

  class ReadableByteStreamController {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get byobRequest() {
      const byobRequest = readableByteStreamControllerGetBYOBRequest(thisRecord(this, 'ReadableByteStreamController'));
      return byobRequest === null ? null : byobRequest.object;
    }

    get desiredSize() { return readableByteStreamControllerGetDesiredSize(thisRecord(this, 'ReadableByteStreamController')); }

    close() {
      const controller = thisRecord(this, 'ReadableByteStreamController');
      if (controller.closeRequested) throw new TypeError_('The stream is already closing');
      if (controller.stream.state !== 'readable') throw new TypeError_('The stream is not readable');
      readableByteStreamControllerClose(controller);
    }

    enqueue(chunk) {
      const controller = thisRecord(this, 'ReadableByteStreamController');
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'enqueue' on 'ReadableByteStreamController': 1 argument required");
      convertArrayBufferView(chunk, 'chunk');
      if (getViewByteLength(chunk) === 0) throw new TypeError_('The chunk must have a non-zero byteLength');
      if (arrayBufferByteLengthOf(getViewBuffer(chunk)) === 0) throw new TypeError_("The chunk's buffer must have a non-zero byteLength");
      if (controller.closeRequested) throw new TypeError_('The stream is closing');
      if (controller.stream.state !== 'readable') throw new TypeError_('The stream is not readable');
      readableByteStreamControllerEnqueue(controller, chunk);
    }

    error(e = undefined) {
      readableByteStreamControllerError(thisRecord(this, 'ReadableByteStreamController'), e);
    }
  }

  defineInterface(ReadableByteStreamController, 'ReadableByteStreamController');

  class ReadableStreamBYOBRequest {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get view() { return thisRecord(this, 'ReadableStreamBYOBRequest').view; }

    respond(bytesWritten) {
      const request = thisRecord(this, 'ReadableStreamBYOBRequest');
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'respond' on 'ReadableStreamBYOBRequest': 1 argument required");
      bytesWritten = convertUnsignedLongLongEnforceRange(bytesWritten, 'bytesWritten');
      if (request.controller === undefined) throw new TypeError_('The BYOB request has been invalidated');
      if (isDetachedBuffer(getViewBuffer(request.view))) throw new TypeError_("The view's buffer has been detached");
      readableByteStreamControllerRespond(request.controller, bytesWritten);
    }

    respondWithNewView(view) {
      const request = thisRecord(this, 'ReadableStreamBYOBRequest');
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'respondWithNewView' on 'ReadableStreamBYOBRequest': 1 argument required");
      convertArrayBufferView(view, 'view');
      if (request.controller === undefined) throw new TypeError_('The BYOB request has been invalidated');
      if (isDetachedBuffer(getViewBuffer(view))) throw new TypeError_("The view's buffer has been detached");
      readableByteStreamControllerRespondWithNewView(request.controller, view);
    }
  }

  defineInterface(ReadableStreamBYOBRequest, 'ReadableStreamBYOBRequest');

  function readableByteStreamControllerCallPullIfNeeded(controller) {
    if (!readableByteStreamControllerShouldCallPull(controller)) return;
    if (controller.pulling) {
      controller.pullAgain = true;
      return;
    }

    controller.pulling = true;
    if (controller.onPull !== undefined) controller.onPull();
    const pullPromise = controller.pullAlgorithm();
    uponPromise(pullPromise, () => {
      controller.pulling = false;
      if (controller.pullAgain) {
        controller.pullAgain = false;
        readableByteStreamControllerCallPullIfNeeded(controller);
      }
    }, (e) => readableByteStreamControllerError(controller, e));
  }

  function readableByteStreamControllerClearAlgorithms(controller) {
    controller.pullAlgorithm = undefined;
    controller.cancelAlgorithm = undefined;
  }

  function readableByteStreamControllerClearPendingPullIntos(controller) {
    readableByteStreamControllerInvalidateBYOBRequest(controller);
    controller.pendingPullIntos = new List();
  }

  function readableByteStreamControllerClose(controller) {
    const stream = controller.stream;
    if (controller.closeRequested || stream.state !== 'readable') return;
    if (controller.queueTotalSize > 0) {
      controller.closeRequested = true;
      return;
    }

    if (controller.pendingPullIntos.size > 0) {
      const firstPendingPullInto = controller.pendingPullIntos.peek();
      if (firstPendingPullInto.bytesFilled % firstPendingPullInto.elementSize !== 0) {
        const e = new TypeError_('Insufficient bytes to fill elements in the given buffer');
        readableByteStreamControllerError(controller, e);
        throw e;
      }
    }

    readableByteStreamControllerClearAlgorithms(controller);
    readableStreamClose(stream);
  }

  function readableByteStreamControllerCommitPullIntoDescriptor(stream, pullIntoDescriptor) {
    let done = false;
    if (stream.state === 'closed') done = true;
    const filledView = readableByteStreamControllerConvertPullIntoDescriptor(pullIntoDescriptor);
    if (pullIntoDescriptor.readerType === 'default') readableStreamFulfillReadRequest(stream, filledView, done);
    else readableStreamFulfillReadIntoRequest(stream, filledView, done);
  }

  function readableByteStreamControllerConvertPullIntoDescriptor(pullIntoDescriptor) {
    const bytesFilled = pullIntoDescriptor.bytesFilled;
    const elementSize = pullIntoDescriptor.elementSize;
    const buffer = transferArrayBuffer(pullIntoDescriptor.buffer);
    return new pullIntoDescriptor.viewConstructor(buffer, pullIntoDescriptor.byteOffset, bytesFilled / elementSize);
  }

  function readableByteStreamControllerEnqueue(controller, chunk) {
    const stream = controller.stream;
    if (controller.closeRequested || stream.state !== 'readable') return;
    const buffer = getViewBuffer(chunk);
    const byteOffset = getViewByteOffset(chunk);
    const byteLength = getViewByteLength(chunk);
    if (isDetachedBuffer(buffer)) throw new TypeError_("The chunk's buffer has been detached");
    const transferredBuffer = transferArrayBuffer(buffer);
    if (controller.pendingPullIntos.size > 0) {
      const firstPendingPullInto = controller.pendingPullIntos.peek();
      if (isDetachedBuffer(firstPendingPullInto.buffer)) throw new TypeError_("The BYOB request's buffer has been detached");
      readableByteStreamControllerInvalidateBYOBRequest(controller);
      firstPendingPullInto.buffer = transferArrayBuffer(firstPendingPullInto.buffer);
      if (firstPendingPullInto.readerType === 'none') readableByteStreamControllerEnqueueDetachedPullIntoToQueue(controller, firstPendingPullInto);
    }

    if (readableStreamHasDefaultReader(stream)) {
      readableByteStreamControllerProcessReadRequestsUsingQueue(controller);
      if (readableStreamGetNumReadRequests(stream) === 0) {
        readableByteStreamControllerEnqueueChunkToQueue(controller, transferredBuffer, byteOffset, byteLength);
      } else {
        if (controller.pendingPullIntos.size > 0) readableByteStreamControllerShiftPendingPullInto(controller);
        const transferredView = new Uint8Array_(transferredBuffer, byteOffset, byteLength);
        readableStreamFulfillReadRequest(stream, transferredView, false);
      }
    } else if (readableStreamHasBYOBReader(stream)) {
      readableByteStreamControllerEnqueueChunkToQueue(controller, transferredBuffer, byteOffset, byteLength);
      const filledPullIntos = readableByteStreamControllerProcessPullIntoDescriptorsUsingQueue(controller);
      commitPullIntoDescriptors(stream, filledPullIntos);
    } else {
      readableByteStreamControllerEnqueueChunkToQueue(controller, transferredBuffer, byteOffset, byteLength);
    }

    readableByteStreamControllerCallPullIfNeeded(controller);
  }

  function readableByteStreamControllerEnqueueChunkToQueue(controller, buffer, byteOffset, byteLength) {
    const entry = ObjectCreate(null);
    entry.buffer = buffer;
    entry.byteOffset = byteOffset;
    entry.byteLength = byteLength;
    controller.queue.append(entry);
    controller.queueTotalSize += byteLength;
  }

  function readableByteStreamControllerEnqueueClonedChunkToQueue(controller, buffer, byteOffset, byteLength) {
    let cloneResult;
    try {
      cloneResult = cloneArrayBuffer(buffer, byteOffset, byteLength);
    } catch (error) {
      readableByteStreamControllerError(controller, error);
      throw error;
    }

    readableByteStreamControllerEnqueueChunkToQueue(controller, cloneResult, 0, byteLength);
  }

  function readableByteStreamControllerEnqueueDetachedPullIntoToQueue(controller, pullIntoDescriptor) {
    if (pullIntoDescriptor.bytesFilled > 0) {
      readableByteStreamControllerEnqueueClonedChunkToQueue(controller, pullIntoDescriptor.buffer, pullIntoDescriptor.byteOffset, pullIntoDescriptor.bytesFilled);
    }

    readableByteStreamControllerShiftPendingPullInto(controller);
  }

  function readableByteStreamControllerFillPullIntoDescriptorFromQueue(controller, pullIntoDescriptor) {
    const maxBytesToCopy = MathMin(controller.queueTotalSize, pullIntoDescriptor.byteLength - pullIntoDescriptor.bytesFilled);
    const maxBytesFilled = pullIntoDescriptor.bytesFilled + maxBytesToCopy;
    let totalBytesToCopyRemaining = maxBytesToCopy;
    let ready = false;
    const remainderBytes = maxBytesFilled % pullIntoDescriptor.elementSize;
    const maxAlignedBytes = maxBytesFilled - remainderBytes;
    if (maxAlignedBytes >= pullIntoDescriptor.minimumFill) {
      totalBytesToCopyRemaining = maxAlignedBytes - pullIntoDescriptor.bytesFilled;
      ready = true;
    }

    const queue = controller.queue;
    while (totalBytesToCopyRemaining > 0) {
      const headOfQueue = queue.peek();
      const bytesToCopy = MathMin(totalBytesToCopyRemaining, headOfQueue.byteLength);
      const destStart = pullIntoDescriptor.byteOffset + pullIntoDescriptor.bytesFilled;
      copyDataBlockBytes(pullIntoDescriptor.buffer, destStart, headOfQueue.buffer, headOfQueue.byteOffset, bytesToCopy);
      if (headOfQueue.byteLength === bytesToCopy) {
        queue.shift();
      } else {
        headOfQueue.byteOffset += bytesToCopy;
        headOfQueue.byteLength -= bytesToCopy;
      }

      controller.queueTotalSize -= bytesToCopy;
      readableByteStreamControllerFillHeadPullIntoDescriptor(controller, bytesToCopy, pullIntoDescriptor);
      totalBytesToCopyRemaining -= bytesToCopy;
    }

    return ready;
  }

  function readableByteStreamControllerFillReadRequestFromQueue(controller, readRequest) {
    const entry = controller.queue.shift();
    controller.queueTotalSize -= entry.byteLength;
    readableByteStreamControllerHandleQueueDrain(controller);
    const view = new Uint8Array_(entry.buffer, entry.byteOffset, entry.byteLength);
    readRequest.chunk(view, createIterResultObject);
  }

  function readableByteStreamControllerGetBYOBRequest(controller) {
    if (controller.byobRequest === null && controller.pendingPullIntos.size > 0) {
      const firstDescriptor = controller.pendingPullIntos.peek();
      const view = new Uint8Array_(firstDescriptor.buffer, firstDescriptor.byteOffset + firstDescriptor.bytesFilled, firstDescriptor.byteLength - firstDescriptor.bytesFilled);
      const byobRequest = createObject(controller.stream.realm, 'ReadableStreamBYOBRequest');
      byobRequest.controller = controller;
      byobRequest.view = view;
      controller.byobRequest = byobRequest;
    }

    return controller.byobRequest;
  }

  function readableByteStreamControllerGetDesiredSize(controller) {
    const state = controller.stream.state;
    if (state === 'errored') return null;
    if (state === 'closed') return 0;
    return controller.strategyHWM - controller.queueTotalSize;
  }

  function readableByteStreamControllerHandleQueueDrain(controller) {
    if (controller.queueTotalSize === 0 && controller.closeRequested) {
      readableByteStreamControllerClearAlgorithms(controller);
      readableStreamClose(controller.stream);
    } else {
      readableByteStreamControllerCallPullIfNeeded(controller);
    }
  }

  function readableByteStreamControllerInvalidateBYOBRequest(controller) {
    if (controller.byobRequest === null) return;
    controller.byobRequest.controller = undefined;
    controller.byobRequest.view = null;
    controller.byobRequest = null;
  }

  function commitPullIntoDescriptors(stream, filledPullIntos) {
    for (let i = 0; i < filledPullIntos.length; i++) readableByteStreamControllerCommitPullIntoDescriptor(stream, filledPullIntos[i]);
  }

  function readableByteStreamControllerProcessPullIntoDescriptorsUsingQueue(controller) {
    const filledPullIntos = createList();
    while (controller.pendingPullIntos.size > 0) {
      if (controller.queueTotalSize === 0) break;
      const pullIntoDescriptor = controller.pendingPullIntos.peek();
      if (readableByteStreamControllerFillPullIntoDescriptorFromQueue(controller, pullIntoDescriptor)) {
        readableByteStreamControllerShiftPendingPullInto(controller);
        filledPullIntos[filledPullIntos.length] = pullIntoDescriptor;
      }
    }

    return filledPullIntos;
  }

  function readableByteStreamControllerProcessReadRequestsUsingQueue(controller) {
    const reader = controller.stream.reader;
    while (reader.readRequests.size > 0) {
      if (controller.queueTotalSize === 0) return;
      const readRequest = reader.readRequests.shift();
      readableByteStreamControllerFillReadRequestFromQueue(controller, readRequest);
    }
  }

  function readableByteStreamControllerPullInto(controller, view, min, readIntoRequest) {
    const stream = controller.stream;
    let elementSize = 1;
    let ctor = DataView_;
    const kind = getViewKind(view);
    if (kind !== 'DataView') {
      elementSize = elementSizes[kind];
      ctor = typedArrayConstructors[kind];
    }

    const minimumFill = min * elementSize;
    const byteOffset = getViewByteOffset(view);
    const byteLength = getViewByteLength(view);
    let buffer;
    try {
      buffer = transferArrayBuffer(getViewBuffer(view));
    } catch (error) {
      readIntoRequest.error(error);
      return;
    }

    const pullIntoDescriptor = ObjectCreate(null);
    pullIntoDescriptor.buffer = buffer;
    pullIntoDescriptor.bufferByteLength = arrayBufferByteLengthOf(buffer);
    pullIntoDescriptor.byteOffset = byteOffset;
    pullIntoDescriptor.byteLength = byteLength;
    pullIntoDescriptor.bytesFilled = 0;
    pullIntoDescriptor.minimumFill = minimumFill;
    pullIntoDescriptor.elementSize = elementSize;
    pullIntoDescriptor.viewConstructor = ctor;
    pullIntoDescriptor.readerType = 'byob';
    if (controller.pendingPullIntos.size > 0) {
      controller.pendingPullIntos.append(pullIntoDescriptor);
      readableStreamAddReadIntoRequest(stream, readIntoRequest);
      return;
    }

    if (stream.state === 'closed') {
      const emptyView = new ctor(pullIntoDescriptor.buffer, pullIntoDescriptor.byteOffset, 0);
      readIntoRequest.close(emptyView, createIterResultObject);
      return;
    }

    if (controller.queueTotalSize > 0) {
      if (readableByteStreamControllerFillPullIntoDescriptorFromQueue(controller, pullIntoDescriptor)) {
        const filledView = readableByteStreamControllerConvertPullIntoDescriptor(pullIntoDescriptor);
        readableByteStreamControllerHandleQueueDrain(controller);
        readIntoRequest.chunk(filledView, createIterResultObject);
        return;
      }

      if (controller.closeRequested) {
        const e = new TypeError_('Insufficient bytes to fill elements in the given buffer');
        readableByteStreamControllerError(controller, e);
        readIntoRequest.error(e);
        return;
      }
    }

    controller.pendingPullIntos.append(pullIntoDescriptor);
    readableStreamAddReadIntoRequest(stream, readIntoRequest);
    readableByteStreamControllerCallPullIfNeeded(controller);
  }

  function readableByteStreamControllerRespond(controller, bytesWritten) {
    const firstDescriptor = controller.pendingPullIntos.peek();
    const state = controller.stream.state;
    if (state === 'closed') {
      if (bytesWritten !== 0) throw new TypeError_('bytesWritten must be 0 when calling respond() on a closed stream');
    } else {
      if (bytesWritten === 0) throw new TypeError_('bytesWritten must be greater than 0 when calling respond() on a readable stream');
      if (firstDescriptor.bytesFilled + bytesWritten > firstDescriptor.byteLength) throw new RangeError_('bytesWritten out of range');
    }

    firstDescriptor.buffer = transferArrayBuffer(firstDescriptor.buffer);
    readableByteStreamControllerRespondInternal(controller, bytesWritten);
  }

  function readableByteStreamControllerRespondInClosedState(controller, firstDescriptor) {
    if (firstDescriptor.readerType === 'none') readableByteStreamControllerShiftPendingPullInto(controller);
    const stream = controller.stream;
    if (readableStreamHasBYOBReader(stream)) {
      const filledPullIntos = createList();
      while (filledPullIntos.length < readableStreamGetNumReadIntoRequests(stream)) {
        filledPullIntos[filledPullIntos.length] = readableByteStreamControllerShiftPendingPullInto(controller);
      }

      commitPullIntoDescriptors(stream, filledPullIntos);
    }
  }

  function readableByteStreamControllerRespondInReadableState(controller, bytesWritten, pullIntoDescriptor) {
    readableByteStreamControllerFillHeadPullIntoDescriptor(controller, bytesWritten, pullIntoDescriptor);
    if (pullIntoDescriptor.readerType === 'none') {
      readableByteStreamControllerEnqueueDetachedPullIntoToQueue(controller, pullIntoDescriptor);
      const filledPullIntos = readableByteStreamControllerProcessPullIntoDescriptorsUsingQueue(controller);
      commitPullIntoDescriptors(controller.stream, filledPullIntos);
      return;
    }

    if (pullIntoDescriptor.bytesFilled < pullIntoDescriptor.minimumFill) return;
    readableByteStreamControllerShiftPendingPullInto(controller);
    const remainderSize = pullIntoDescriptor.bytesFilled % pullIntoDescriptor.elementSize;
    if (remainderSize > 0) {
      const end = pullIntoDescriptor.byteOffset + pullIntoDescriptor.bytesFilled;
      readableByteStreamControllerEnqueueClonedChunkToQueue(controller, pullIntoDescriptor.buffer, end - remainderSize, remainderSize);
    }

    pullIntoDescriptor.bytesFilled -= remainderSize;
    const filledPullIntos = readableByteStreamControllerProcessPullIntoDescriptorsUsingQueue(controller);
    readableByteStreamControllerCommitPullIntoDescriptor(controller.stream, pullIntoDescriptor);
    commitPullIntoDescriptors(controller.stream, filledPullIntos);
  }

  function readableByteStreamControllerRespondInternal(controller, bytesWritten) {
    const firstDescriptor = controller.pendingPullIntos.peek();
    readableByteStreamControllerInvalidateBYOBRequest(controller);
    const state = controller.stream.state;
    if (state === 'closed') readableByteStreamControllerRespondInClosedState(controller, firstDescriptor);
    else readableByteStreamControllerRespondInReadableState(controller, bytesWritten, firstDescriptor);
    readableByteStreamControllerCallPullIfNeeded(controller);
  }

  function readableByteStreamControllerRespondWithNewView(controller, view) {
    const firstDescriptor = controller.pendingPullIntos.peek();
    const state = controller.stream.state;
    const viewByteLength = getViewByteLength(view);
    if (state === 'closed') {
      if (viewByteLength !== 0) throw new TypeError_("The view's length must be 0 when calling respondWithNewView() on a closed stream");
    } else if (viewByteLength === 0) {
      throw new TypeError_("The view's length must be greater than 0 when calling respondWithNewView() on a readable stream");
    }

    const viewBuffer = getViewBuffer(view);
    if (firstDescriptor.byteOffset + firstDescriptor.bytesFilled !== getViewByteOffset(view)) throw new RangeError_('The region specified by view does not match byobRequest');
    if (firstDescriptor.bufferByteLength !== arrayBufferByteLengthOf(viewBuffer)) throw new RangeError_('The buffer of view has different capacity than byobRequest');
    if (firstDescriptor.bytesFilled + viewByteLength > firstDescriptor.byteLength) throw new RangeError_('The region specified by view is larger than byobRequest');
    firstDescriptor.buffer = transferArrayBuffer(viewBuffer);
    readableByteStreamControllerRespondInternal(controller, viewByteLength);
  }

  const readableByteStreamControllerShiftPendingPullInto = (controller) => controller.pendingPullIntos.shift();

  function readableByteStreamControllerShouldCallPull(controller) {
    const stream = controller.stream;
    if (stream.state !== 'readable') return false;
    if (controller.closeRequested) return false;
    if (!controller.started) return false;
    if (readableStreamHasDefaultReader(stream) && readableStreamGetNumReadRequests(stream) > 0) return true;
    if (readableStreamHasBYOBReader(stream) && readableStreamGetNumReadIntoRequests(stream) > 0) return true;
    return readableByteStreamControllerGetDesiredSize(controller) > 0;
  }

  function readableByteStreamControllerFillHeadPullIntoDescriptor(controller, size, pullIntoDescriptor) {
    pullIntoDescriptor.bytesFilled += size;
  }

  function readableByteStreamControllerError(controller, e) {
    const stream = controller.stream;
    if (stream.state !== 'readable') return;
    readableByteStreamControllerClearPendingPullIntos(controller);
    resetQueue(controller);
    readableByteStreamControllerClearAlgorithms(controller);
    readableStreamError(stream, e);
  }

  function setUpReadableByteStreamController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark, autoAllocateChunkSize) {
    controller.stream = stream;
    controller.pullAgain = false;
    controller.pulling = false;
    controller.onPull = undefined;
    controller.byobRequest = null;
    resetQueue(controller);
    controller.closeRequested = false;
    controller.started = false;
    controller.strategyHWM = highWaterMark;
    controller.pullAlgorithm = pullAlgorithm;
    controller.cancelAlgorithm = cancelAlgorithm;
    controller.autoAllocateChunkSize = autoAllocateChunkSize;
    controller.pendingPullIntos = new List();
    controller.cancelSteps = (reason) => {
      readableByteStreamControllerClearPendingPullIntos(controller);
      resetQueue(controller);
      const result = controller.cancelAlgorithm(reason);
      readableByteStreamControllerClearAlgorithms(controller);
      return result;
    };
    controller.pullSteps = (readRequest) => {
      if (controller.queueTotalSize > 0) {
        readableByteStreamControllerFillReadRequestFromQueue(controller, readRequest);
        return;
      }

      const chunkSize = controller.autoAllocateChunkSize;
      if (chunkSize !== undefined) {
        let buffer;
        try {
          buffer = new ArrayBuffer_(chunkSize);
        } catch (error) {
          readRequest.error(error);
          return;
        }

        const pullIntoDescriptor = ObjectCreate(null);
        pullIntoDescriptor.buffer = buffer;
        pullIntoDescriptor.bufferByteLength = chunkSize;
        pullIntoDescriptor.byteOffset = 0;
        pullIntoDescriptor.byteLength = chunkSize;
        pullIntoDescriptor.bytesFilled = 0;
        pullIntoDescriptor.minimumFill = 1;
        pullIntoDescriptor.elementSize = 1;
        pullIntoDescriptor.viewConstructor = Uint8Array_;
        pullIntoDescriptor.readerType = 'default';
        controller.pendingPullIntos.append(pullIntoDescriptor);
      }

      readableStreamAddReadRequest(stream, readRequest);
      readableByteStreamControllerCallPullIfNeeded(controller);
    };
    controller.releaseSteps = () => {
      if (controller.pendingPullIntos.size > 0) {
        const firstPendingPullInto = controller.pendingPullIntos.peek();
        firstPendingPullInto.readerType = 'none';
        controller.pendingPullIntos = new List();
        controller.pendingPullIntos.append(firstPendingPullInto);
      }
    };
    stream.controller = controller;
    const startResult = startAlgorithm();
    uponPromise(promiseResolvedWith(startResult), () => {
      controller.started = true;
      readableByteStreamControllerCallPullIfNeeded(controller);
    }, (r) => readableByteStreamControllerError(controller, r));
  }

  function setUpReadableByteStreamControllerFromUnderlyingSource(stream, underlyingSource, underlyingSourceDict, highWaterMark) {
    const controller = createObject(stream.realm, 'ReadableByteStreamController');
    let startAlgorithm = () => undefined;
    let pullAlgorithm = () => promiseResolvedWith(undefined);
    let cancelAlgorithm = () => promiseResolvedWith(undefined);
    const { start, pull, cancel } = underlyingSourceDict;
    if (start !== undefined) startAlgorithm = () => apply(start, underlyingSource, [controller.object]);
    if (pull !== undefined) pullAlgorithm = () => promiseCall(pull, underlyingSource, [controller.object]);
    if (cancel !== undefined) cancelAlgorithm = (reason) => promiseCall(cancel, underlyingSource, [reason]);
    const autoAllocateChunkSize = underlyingSourceDict.autoAllocateChunkSize;
    if (autoAllocateChunkSize === 0) throw new TypeError_('autoAllocateChunkSize must be greater than 0');
    setUpReadableByteStreamController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, highWaterMark, autoAllocateChunkSize);
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WritableStream (https://streams.spec.whatwg.org/#ws-class)
  // ------------------------------------------------------------------------------------------------------------------

  function convertUnderlyingSink(value) {
    const result = ObjectCreate(null);
    const abort = getMember(value, 'abort');
    result.abort = abort === undefined ? undefined : convertCallback(abort, 'underlyingSink.abort');
    const close = getMember(value, 'close');
    result.close = close === undefined ? undefined : convertCallback(close, 'underlyingSink.close');
    const start = getMember(value, 'start');
    result.start = start === undefined ? undefined : convertCallback(start, 'underlyingSink.start');
    result.type = getMember(value, 'type');
    const write = getMember(value, 'write');
    result.write = write === undefined ? undefined : convertCallback(write, 'underlyingSink.write');
    return result;
  }

  class WritableStream {
    constructor(underlyingSink = undefined, strategy = undefined) {
      if (underlyingSink === undefined) underlyingSink = null;
      else convertObject(underlyingSink, 'underlyingSink');
      const strategyDict = convertQueuingStrategy(strategy, 'strategy');
      const underlyingSinkDict = convertUnderlyingSink(underlyingSink);
      if (underlyingSinkDict.type !== undefined) throw new RangeError_('Invalid type is specified');
      const stream = createRecord(this, 'WritableStream');
      initializeWritableStream(stream);
      const sizeAlgorithm = extractSizeAlgorithm(strategyDict);
      const highWaterMark = extractHighWaterMark(strategyDict, 1);
      setUpWritableStreamDefaultControllerFromUnderlyingSink(stream, underlyingSink, underlyingSinkDict, highWaterMark, sizeAlgorithm);
    }

    get locked() { return isWritableStreamLocked(thisRecord(this, 'WritableStream')); }

    abort(reason = undefined) {
      return promiseOperation(() => {
        const stream = thisRecord(this, 'WritableStream');
        if (isWritableStreamLocked(stream)) return promiseRejectedWith(new TypeError_('Cannot abort a stream that already has a writer'));
        return writableStreamAbort(stream, reason);
      });
    }

    close() {
      return promiseOperation(() => {
        const stream = thisRecord(this, 'WritableStream');
        if (isWritableStreamLocked(stream)) return promiseRejectedWith(new TypeError_('Cannot close a stream that already has a writer'));
        if (writableStreamCloseQueuedOrInFlight(stream)) return promiseRejectedWith(new TypeError_('Cannot close an already-closing stream'));
        return writableStreamClose(stream);
      });
    }

    getWriter() {
      return acquireWritableStreamDefaultWriter(thisRecord(this, 'WritableStream')).object;
    }
  }

  defineInterface(WritableStream, 'WritableStream');

  function acquireWritableStreamDefaultWriter(stream) {
    const writer = createObject(stream.realm, 'WritableStreamDefaultWriter');
    setUpWritableStreamDefaultWriter(writer, stream);
    return writer;
  }

  function createWritableStream(objectRealm, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, highWaterMark = 1, sizeAlgorithm = () => 1) {
    const stream = createObject(objectRealm, 'WritableStream');
    initializeWritableStream(stream);
    const controller = createObject(objectRealm, 'WritableStreamDefaultController');
    setUpWritableStreamDefaultController(stream, controller, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, highWaterMark, sizeAlgorithm);
    return stream;
  }

  function initializeWritableStream(stream) {
    stream.state = 'writable';
    stream.storedError = undefined;
    stream.writer = undefined;
    stream.controller = undefined;
    stream.inFlightWriteRequest = undefined;
    stream.closeRequest = undefined;
    stream.inFlightCloseRequest = undefined;
    stream.pendingAbortRequest = undefined;
    stream.writeRequests = new List();
    stream.backpressure = false;
  }

  const isWritableStreamLocked = (stream) => stream.writer !== undefined;

  function writableStreamAbort(stream, reason) {
    if (stream.state === 'closed' || stream.state === 'errored') return promiseResolvedWith(undefined);
    apply(abortControllerAbort, stream.controller.abortController, [reason]);
    const state = stream.state;
    if (state === 'closed' || state === 'errored') return promiseResolvedWith(undefined);
    if (stream.pendingAbortRequest !== undefined) return stream.pendingAbortRequest.promise.promise;
    let wasAlreadyErroring = false;
    if (state === 'erroring') {
      wasAlreadyErroring = true;
      reason = undefined;
    }

    const promise = newPromise();
    const pendingAbortRequest = ObjectCreate(null);
    pendingAbortRequest.promise = promise;
    pendingAbortRequest.reason = reason;
    pendingAbortRequest.wasAlreadyErroring = wasAlreadyErroring;
    stream.pendingAbortRequest = pendingAbortRequest;
    if (!wasAlreadyErroring) writableStreamStartErroring(stream, reason);
    return promise.promise;
  }

  function writableStreamClose(stream) {
    const state = stream.state;
    if (state === 'closed' || state === 'errored') return promiseRejectedWith(new TypeError_(`The stream (in ${state} state) is not in the writable state and cannot be closed`));
    const promise = newPromise();
    stream.closeRequest = promise;
    const writer = stream.writer;
    if (writer !== undefined && stream.backpressure && state === 'writable') resolvePromise(writer.readyPromise, undefined);
    writableStreamDefaultControllerClose(stream.controller);
    return promise.promise;
  }

  function writableStreamAddWriteRequest(stream) {
    const promise = newPromise();
    stream.writeRequests.append(promise);
    return promise.promise;
  }

  const writableStreamCloseQueuedOrInFlight = (stream) => stream.closeRequest !== undefined || stream.inFlightCloseRequest !== undefined;

  function writableStreamDealWithRejection(stream, error) {
    if (stream.state === 'writable') {
      writableStreamStartErroring(stream, error);
      return;
    }

    writableStreamFinishErroring(stream);
  }

  function writableStreamFinishErroring(stream) {
    stream.state = 'errored';
    resetQueue(stream.controller);
    const storedError = stream.storedError;
    const writeRequests = stream.writeRequests.toArray();
    for (let i = 0; i < writeRequests.length; i++) rejectPromise(writeRequests[i], storedError);
    stream.writeRequests = new List();
    if (stream.pendingAbortRequest === undefined) {
      writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
      return;
    }

    const abortRequest = stream.pendingAbortRequest;
    stream.pendingAbortRequest = undefined;
    if (abortRequest.wasAlreadyErroring) {
      rejectPromise(abortRequest.promise, storedError);
      writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
      return;
    }

    const promise = stream.controller.abortSteps(abortRequest.reason);
    uponPromise(promise, () => {
      resolvePromise(abortRequest.promise, undefined);
      writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
    }, (reason) => {
      rejectPromise(abortRequest.promise, reason);
      writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
    });
  }

  function writableStreamFinishInFlightClose(stream) {
    resolvePromise(stream.inFlightCloseRequest, undefined);
    stream.inFlightCloseRequest = undefined;
    if (stream.state === 'erroring') {
      stream.storedError = undefined;
      if (stream.pendingAbortRequest !== undefined) {
        resolvePromise(stream.pendingAbortRequest.promise, undefined);
        stream.pendingAbortRequest = undefined;
      }
    }

    stream.state = 'closed';
    const writer = stream.writer;
    if (writer !== undefined) resolvePromise(writer.closedPromise, undefined);
  }

  function writableStreamFinishInFlightCloseWithError(stream, error) {
    rejectPromise(stream.inFlightCloseRequest, error);
    stream.inFlightCloseRequest = undefined;
    if (stream.pendingAbortRequest !== undefined) {
      rejectPromise(stream.pendingAbortRequest.promise, error);
      stream.pendingAbortRequest = undefined;
    }

    writableStreamDealWithRejection(stream, error);
  }

  function writableStreamFinishInFlightWrite(stream) {
    resolvePromise(stream.inFlightWriteRequest, undefined);
    stream.inFlightWriteRequest = undefined;
  }

  function writableStreamFinishInFlightWriteWithError(stream, error) {
    rejectPromise(stream.inFlightWriteRequest, error);
    stream.inFlightWriteRequest = undefined;
    writableStreamDealWithRejection(stream, error);
  }

  const writableStreamHasOperationMarkedInFlight = (stream) => stream.inFlightWriteRequest !== undefined || stream.inFlightCloseRequest !== undefined;

  function writableStreamMarkCloseRequestInFlight(stream) {
    stream.inFlightCloseRequest = stream.closeRequest;
    stream.closeRequest = undefined;
  }

  function writableStreamMarkFirstWriteRequestInFlight(stream) {
    stream.inFlightWriteRequest = stream.writeRequests.shift();
  }

  function writableStreamRejectCloseAndClosedPromiseIfNeeded(stream) {
    if (stream.closeRequest !== undefined) {
      rejectPromise(stream.closeRequest, stream.storedError);
      stream.closeRequest = undefined;
    }

    const writer = stream.writer;
    if (writer !== undefined) {
      rejectPromise(writer.closedPromise, stream.storedError);
      setPromiseIsHandledToTrue(writer.closedPromise.promise);
    }
  }

  function writableStreamStartErroring(stream, reason) {
    const controller = stream.controller;
    stream.state = 'erroring';
    stream.storedError = reason;
    const writer = stream.writer;
    if (writer !== undefined) writableStreamDefaultWriterEnsureReadyPromiseRejected(writer, reason);
    if (!writableStreamHasOperationMarkedInFlight(stream) && controller.started) writableStreamFinishErroring(stream);
  }

  function writableStreamUpdateBackpressure(stream, backpressure) {
    const writer = stream.writer;
    if (writer !== undefined && backpressure !== stream.backpressure) {
      if (backpressure) writer.readyPromise = newPromise();
      else resolvePromise(writer.readyPromise, undefined);
    }

    stream.backpressure = backpressure;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WritableStreamDefaultWriter (https://streams.spec.whatwg.org/#default-writer-class)
  // ------------------------------------------------------------------------------------------------------------------

  class WritableStreamDefaultWriter {
    constructor(stream) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'WritableStreamDefaultWriter': 1 argument required");
      const streamRecord = getRecord(stream, 'WritableStream');
      if (streamRecord === undefined) throw new TypeError_('The argument is not a WritableStream');
      setUpWritableStreamDefaultWriter(createRecord(this, 'WritableStreamDefaultWriter'), streamRecord);
    }

    get closed() {
      return promiseOperation(() => thisRecord(this, 'WritableStreamDefaultWriter').closedPromise.promise);
    }

    get desiredSize() {
      const writer = thisRecord(this, 'WritableStreamDefaultWriter');
      if (writer.stream === undefined) throw new TypeError_('The writer is released');
      return writableStreamDefaultWriterGetDesiredSize(writer);
    }

    get ready() {
      return promiseOperation(() => thisRecord(this, 'WritableStreamDefaultWriter').readyPromise.promise);
    }

    abort(reason = undefined) {
      return promiseOperation(() => {
        const writer = thisRecord(this, 'WritableStreamDefaultWriter');
        if (writer.stream === undefined) return promiseRejectedWith(new TypeError_('The writer is released'));
        return writableStreamAbort(writer.stream, reason);
      });
    }

    close() {
      return promiseOperation(() => {
        const writer = thisRecord(this, 'WritableStreamDefaultWriter');
        const stream = writer.stream;
        if (stream === undefined) return promiseRejectedWith(new TypeError_('The writer is released'));
        if (writableStreamCloseQueuedOrInFlight(stream)) return promiseRejectedWith(new TypeError_('Cannot close an already-closing stream'));
        return writableStreamClose(stream);
      });
    }

    releaseLock() {
      const writer = thisRecord(this, 'WritableStreamDefaultWriter');
      if (writer.stream === undefined) return;
      writableStreamDefaultWriterRelease(writer);
    }

    write(chunk = undefined) {
      return promiseOperation(() => {
        const writer = thisRecord(this, 'WritableStreamDefaultWriter');
        if (writer.stream === undefined) return promiseRejectedWith(new TypeError_('The writer is released'));
        return writableStreamDefaultWriterWrite(writer, chunk);
      });
    }
  }

  defineInterface(WritableStreamDefaultWriter, 'WritableStreamDefaultWriter');

  function setUpWritableStreamDefaultWriter(writer, stream) {
    if (isWritableStreamLocked(stream)) throw new TypeError_('The stream is locked');
    writer.stream = stream;
    stream.writer = writer;
    const state = stream.state;
    if (state === 'writable') {
      writer.readyPromise = !writableStreamCloseQueuedOrInFlight(stream) && stream.backpressure ? newPromise() : resolvedDeferred(undefined);
      writer.closedPromise = newPromise();
    } else if (state === 'erroring') {
      writer.readyPromise = rejectedDeferred(stream.storedError);
      writer.closedPromise = newPromise();
    } else if (state === 'closed') {
      writer.readyPromise = resolvedDeferred(undefined);
      writer.closedPromise = resolvedDeferred(undefined);
    } else {
      writer.readyPromise = rejectedDeferred(stream.storedError);
      writer.closedPromise = rejectedDeferred(stream.storedError);
    }
  }

  function writableStreamDefaultWriterCloseWithErrorPropagation(writer) {
    const stream = writer.stream;
    const state = stream.state;
    if (writableStreamCloseQueuedOrInFlight(stream) || state === 'closed') return promiseResolvedWith(undefined);
    if (state === 'errored') return promiseRejectedWith(stream.storedError);
    return writableStreamClose(stream);
  }

  function writableStreamDefaultWriterEnsureClosedPromiseRejected(writer, error) {
    if (writer.closedPromise.state === 'pending') rejectPromise(writer.closedPromise, error);
    else writer.closedPromise = rejectedDeferred(error);
    setPromiseIsHandledToTrue(writer.closedPromise.promise);
  }

  function writableStreamDefaultWriterEnsureReadyPromiseRejected(writer, error) {
    if (writer.readyPromise.state === 'pending') rejectPromise(writer.readyPromise, error);
    else writer.readyPromise = rejectedDeferred(error);
    setPromiseIsHandledToTrue(writer.readyPromise.promise);
  }

  function writableStreamDefaultWriterGetDesiredSize(writer) {
    const stream = writer.stream;
    const state = stream.state;
    if (state === 'errored' || state === 'erroring') return null;
    if (state === 'closed') return 0;
    return writableStreamDefaultControllerGetDesiredSize(stream.controller);
  }

  function writableStreamDefaultWriterRelease(writer) {
    const stream = writer.stream;
    const releasedError = new TypeError_('The writer was released');
    writableStreamDefaultWriterEnsureReadyPromiseRejected(writer, releasedError);
    writableStreamDefaultWriterEnsureClosedPromiseRejected(writer, releasedError);
    stream.writer = undefined;
    writer.stream = undefined;
  }

  function writableStreamDefaultWriterWrite(writer, chunk) {
    const stream = writer.stream;
    const controller = stream.controller;
    const chunkSize = writableStreamDefaultControllerGetChunkSize(controller, chunk);
    if (stream !== writer.stream) return promiseRejectedWith(new TypeError_('The writer was released'));
    const state = stream.state;
    if (state === 'errored') return promiseRejectedWith(stream.storedError);
    if (writableStreamCloseQueuedOrInFlight(stream) || state === 'closed') return promiseRejectedWith(new TypeError_('The stream is closing or closed and cannot be written to'));
    if (state === 'erroring') return promiseRejectedWith(stream.storedError);
    const promise = writableStreamAddWriteRequest(stream);
    writableStreamDefaultControllerWrite(controller, chunk, chunkSize);
    return promise;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WritableStreamDefaultController (https://streams.spec.whatwg.org/#ws-default-controller-class)
  // ------------------------------------------------------------------------------------------------------------------

  const closeSentinel = ObjectCreate(null);

  class WritableStreamDefaultController {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get signal() {
      return apply(abortControllerSignal, thisRecord(this, 'WritableStreamDefaultController').abortController, noArguments);
    }

    error(e = undefined) {
      const controller = thisRecord(this, 'WritableStreamDefaultController');
      if (controller.stream.state !== 'writable') return;
      writableStreamDefaultControllerError(controller, e);
    }
  }

  defineInterface(WritableStreamDefaultController, 'WritableStreamDefaultController');

  function setUpWritableStreamDefaultController(stream, controller, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, highWaterMark, sizeAlgorithm) {
    controller.stream = stream;
    stream.controller = controller;
    resetQueue(controller);
    controller.abortController = new stream.realm.AbortController();
    controller.started = false;
    controller.strategySizeAlgorithm = sizeAlgorithm;
    controller.strategyHWM = highWaterMark;
    controller.writeAlgorithm = writeAlgorithm;
    controller.closeAlgorithm = closeAlgorithm;
    controller.abortAlgorithm = abortAlgorithm;
    controller.abortSteps = (reason) => {
      const result = controller.abortAlgorithm(reason);
      writableStreamDefaultControllerClearAlgorithms(controller);
      return result;
    };
    const backpressure = writableStreamDefaultControllerGetBackpressure(controller);
    writableStreamUpdateBackpressure(stream, backpressure);
    const startResult = startAlgorithm();
    uponPromise(promiseResolvedWith(startResult), () => {
      controller.started = true;
      writableStreamDefaultControllerAdvanceQueueIfNeeded(controller);
    }, (r) => {
      controller.started = true;
      writableStreamDealWithRejection(stream, r);
    });
  }

  function setUpWritableStreamDefaultControllerFromUnderlyingSink(stream, underlyingSink, underlyingSinkDict, highWaterMark, sizeAlgorithm) {
    const controller = createObject(stream.realm, 'WritableStreamDefaultController');
    let startAlgorithm = () => undefined;
    let writeAlgorithm = () => promiseResolvedWith(undefined);
    let closeAlgorithm = () => promiseResolvedWith(undefined);
    let abortAlgorithm = () => promiseResolvedWith(undefined);
    const { start, write, close, abort } = underlyingSinkDict;
    if (start !== undefined) startAlgorithm = () => apply(start, underlyingSink, [controller.object]);
    if (write !== undefined) writeAlgorithm = (chunk) => promiseCall(write, underlyingSink, [chunk, controller.object]);
    if (close !== undefined) closeAlgorithm = () => promiseCall(close, underlyingSink, []);
    if (abort !== undefined) abortAlgorithm = (reason) => promiseCall(abort, underlyingSink, [reason]);
    setUpWritableStreamDefaultController(stream, controller, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, highWaterMark, sizeAlgorithm);
  }

  function writableStreamDefaultControllerAdvanceQueueIfNeeded(controller) {
    const stream = controller.stream;
    if (!controller.started) return;
    if (stream.inFlightWriteRequest !== undefined) return;
    const state = stream.state;
    if (state === 'erroring') {
      writableStreamFinishErroring(stream);
      return;
    }

    if (controller.queue.size === 0) return;
    const value = peekQueueValue(controller);
    if (value === closeSentinel) writableStreamDefaultControllerProcessClose(controller);
    else writableStreamDefaultControllerProcessWrite(controller, value);
  }

  function writableStreamDefaultControllerClearAlgorithms(controller) {
    controller.writeAlgorithm = undefined;
    controller.closeAlgorithm = undefined;
    controller.abortAlgorithm = undefined;
    controller.strategySizeAlgorithm = undefined;
  }

  function writableStreamDefaultControllerClose(controller) {
    enqueueValueWithSize(controller, closeSentinel, 0);
    writableStreamDefaultControllerAdvanceQueueIfNeeded(controller);
  }

  function writableStreamDefaultControllerError(controller, error) {
    writableStreamDefaultControllerClearAlgorithms(controller);
    writableStreamStartErroring(controller.stream, error);
  }

  function writableStreamDefaultControllerErrorIfNeeded(controller, error) {
    if (controller.stream.state === 'writable') writableStreamDefaultControllerError(controller, error);
  }

  const writableStreamDefaultControllerGetBackpressure = (controller) => writableStreamDefaultControllerGetDesiredSize(controller) <= 0;

  function writableStreamDefaultControllerGetChunkSize(controller, chunk) {
    if (controller.strategySizeAlgorithm === undefined) return 1;
    try {
      return controller.strategySizeAlgorithm(chunk);
    } catch (error) {
      writableStreamDefaultControllerErrorIfNeeded(controller, error);
      return 1;
    }
  }

  const writableStreamDefaultControllerGetDesiredSize = (controller) => controller.strategyHWM - controller.queueTotalSize;

  function writableStreamDefaultControllerProcessClose(controller) {
    const stream = controller.stream;
    writableStreamMarkCloseRequestInFlight(stream);
    dequeueValue(controller);
    const sinkClosePromise = controller.closeAlgorithm();
    writableStreamDefaultControllerClearAlgorithms(controller);
    uponPromise(sinkClosePromise, () => writableStreamFinishInFlightClose(stream), (reason) => writableStreamFinishInFlightCloseWithError(stream, reason));
  }

  function writableStreamDefaultControllerProcessWrite(controller, chunk) {
    const stream = controller.stream;
    writableStreamMarkFirstWriteRequestInFlight(stream);
    const sinkWritePromise = controller.writeAlgorithm(chunk);
    uponPromise(sinkWritePromise, () => {
      writableStreamFinishInFlightWrite(stream);
      const state = stream.state;
      dequeueValue(controller);
      if (!writableStreamCloseQueuedOrInFlight(stream) && state === 'writable') {
        const backpressure = writableStreamDefaultControllerGetBackpressure(controller);
        writableStreamUpdateBackpressure(stream, backpressure);
      }

      writableStreamDefaultControllerAdvanceQueueIfNeeded(controller);
    }, (reason) => {
      if (stream.state === 'writable') writableStreamDefaultControllerClearAlgorithms(controller);
      writableStreamFinishInFlightWriteWithError(stream, reason);
    });
  }

  function writableStreamDefaultControllerWrite(controller, chunk, chunkSize) {
    try {
      enqueueValueWithSize(controller, chunk, chunkSize);
    } catch (error) {
      writableStreamDefaultControllerErrorIfNeeded(controller, error);
      return;
    }

    const stream = controller.stream;
    if (!writableStreamCloseQueuedOrInFlight(stream) && stream.state === 'writable') {
      const backpressure = writableStreamDefaultControllerGetBackpressure(controller);
      writableStreamUpdateBackpressure(stream, backpressure);
    }

    writableStreamDefaultControllerAdvanceQueueIfNeeded(controller);
  }

  // ------------------------------------------------------------------------------------------------------------------
  // TransformStream (https://streams.spec.whatwg.org/#ts-class)
  // ------------------------------------------------------------------------------------------------------------------

  function convertTransformer(value) {
    const result = ObjectCreate(null);
    const cancel = getMember(value, 'cancel');
    result.cancel = cancel === undefined ? undefined : convertCallback(cancel, 'transformer.cancel');
    const flush = getMember(value, 'flush');
    result.flush = flush === undefined ? undefined : convertCallback(flush, 'transformer.flush');
    result.readableType = getMember(value, 'readableType');
    const start = getMember(value, 'start');
    result.start = start === undefined ? undefined : convertCallback(start, 'transformer.start');
    const transform = getMember(value, 'transform');
    result.transform = transform === undefined ? undefined : convertCallback(transform, 'transformer.transform');
    result.writableType = getMember(value, 'writableType');
    return result;
  }

  class TransformStream {
    constructor(transformer = undefined, writableStrategy = undefined, readableStrategy = undefined) {
      if (transformer === undefined) transformer = null;
      else convertObject(transformer, 'transformer');
      const writableStrategyDict = convertQueuingStrategy(writableStrategy, 'writableStrategy');
      const readableStrategyDict = convertQueuingStrategy(readableStrategy, 'readableStrategy');
      const transformerDict = convertTransformer(transformer);
      if (transformerDict.readableType !== undefined) throw new RangeError_('Invalid readableType specified');
      if (transformerDict.writableType !== undefined) throw new RangeError_('Invalid writableType specified');
      const readableHighWaterMark = extractHighWaterMark(readableStrategyDict, 0);
      const readableSizeAlgorithm = extractSizeAlgorithm(readableStrategyDict);
      const writableHighWaterMark = extractHighWaterMark(writableStrategyDict, 1);
      const writableSizeAlgorithm = extractSizeAlgorithm(writableStrategyDict);
      const startPromise = newPromise();
      const stream = createRecord(this, 'TransformStream');
      initializeTransformStream(stream, startPromise, writableHighWaterMark, writableSizeAlgorithm, readableHighWaterMark, readableSizeAlgorithm);
      setUpTransformStreamDefaultControllerFromTransformer(stream, transformer, transformerDict);
      if (transformerDict.start !== undefined) resolvePromise(startPromise, apply(transformerDict.start, transformer, [stream.controller.object]));
      else resolvePromise(startPromise, undefined);
    }

    get readable() { return thisRecord(this, 'TransformStream').readable.object; }

    get writable() { return thisRecord(this, 'TransformStream').writable.object; }
  }

  defineInterface(TransformStream, 'TransformStream');

  function initializeTransformStream(stream, startPromise, writableHighWaterMark, writableSizeAlgorithm, readableHighWaterMark, readableSizeAlgorithm) {
    const startAlgorithm = () => adopt(startPromise.promise);
    const writeAlgorithm = (chunk) => transformStreamDefaultSinkWriteAlgorithm(stream, chunk);
    const abortAlgorithm = (reason) => transformStreamDefaultSinkAbortAlgorithm(stream, reason);
    const closeAlgorithm = () => transformStreamDefaultSinkCloseAlgorithm(stream);
    stream.writable = createWritableStream(stream.realm, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, writableHighWaterMark, writableSizeAlgorithm);
    const pullAlgorithm = () => transformStreamDefaultSourcePullAlgorithm(stream);
    const cancelAlgorithm = (reason) => transformStreamDefaultSourceCancelAlgorithm(stream, reason);
    stream.readable = createReadableStream(stream.realm, startAlgorithm, pullAlgorithm, cancelAlgorithm, readableHighWaterMark, readableSizeAlgorithm);
    stream.backpressure = undefined;
    stream.backpressureChangePromise = undefined;
    transformStreamSetBackpressure(stream, true);
    stream.controller = undefined;
  }

  function transformStreamError(stream, e) {
    readableStreamDefaultControllerError(stream.readable.controller, e);
    transformStreamErrorWritableAndUnblockWrite(stream, e);
  }

  function transformStreamErrorWritableAndUnblockWrite(stream, e) {
    transformStreamDefaultControllerClearAlgorithms(stream.controller);
    writableStreamDefaultControllerErrorIfNeeded(stream.writable.controller, e);
    transformStreamUnblockWrite(stream);
  }

  function transformStreamUnblockWrite(stream) {
    if (stream.backpressure) transformStreamSetBackpressure(stream, false);
  }

  function transformStreamSetBackpressure(stream, backpressure) {
    if (stream.backpressureChangePromise !== undefined) resolvePromise(stream.backpressureChangePromise, undefined);
    stream.backpressureChangePromise = newPromise();
    stream.backpressure = backpressure;
  }

  class TransformStreamDefaultController {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get desiredSize() {
      const controller = thisRecord(this, 'TransformStreamDefaultController');
      return readableStreamDefaultControllerGetDesiredSize(controller.stream.readable.controller);
    }

    enqueue(chunk = undefined) {
      transformStreamDefaultControllerEnqueue(thisRecord(this, 'TransformStreamDefaultController'), chunk);
    }

    error(reason = undefined) {
      transformStreamDefaultControllerError(thisRecord(this, 'TransformStreamDefaultController'), reason);
    }

    terminate() {
      transformStreamDefaultControllerTerminate(thisRecord(this, 'TransformStreamDefaultController'));
    }
  }

  defineInterface(TransformStreamDefaultController, 'TransformStreamDefaultController');

  function setUpTransformStreamDefaultController(stream, controller, transformAlgorithm, flushAlgorithm, cancelAlgorithm) {
    controller.stream = stream;
    stream.controller = controller;
    controller.transformAlgorithm = transformAlgorithm;
    controller.onTransformError = (error) => {
      transformStreamError(stream, error);
      throw error;
    };
    controller.flushAlgorithm = flushAlgorithm;
    controller.cancelAlgorithm = cancelAlgorithm;
    controller.finishPromise = undefined;
  }

  function setUpTransformStreamDefaultControllerFromTransformer(stream, transformer, transformerDict) {
    const controller = createObject(stream.realm, 'TransformStreamDefaultController');
    let transformAlgorithm = (chunk) => {
      try {
        transformStreamDefaultControllerEnqueue(controller, chunk);
        return promiseResolvedWith(undefined);
      } catch (error) {
        return promiseRejectedWith(error);
      }
    };
    let flushAlgorithm = () => promiseResolvedWith(undefined);
    let cancelAlgorithm = () => promiseResolvedWith(undefined);
    const { transform, flush, cancel } = transformerDict;
    if (transform !== undefined) transformAlgorithm = (chunk) => promiseCall(transform, transformer, [chunk, controller.object]);
    if (flush !== undefined) flushAlgorithm = () => promiseCall(flush, transformer, [controller.object]);
    if (cancel !== undefined) cancelAlgorithm = (reason) => promiseCall(cancel, transformer, [reason]);
    setUpTransformStreamDefaultController(stream, controller, transformAlgorithm, flushAlgorithm, cancelAlgorithm);
  }

  function transformStreamDefaultControllerClearAlgorithms(controller) {
    controller.transformAlgorithm = undefined;
    controller.flushAlgorithm = undefined;
    controller.cancelAlgorithm = undefined;
  }

  function transformStreamDefaultControllerEnqueue(controller, chunk) {
    const stream = controller.stream;
    const readableController = stream.readable.controller;
    if (!readableStreamDefaultControllerCanCloseOrEnqueue(readableController)) throw new TypeError_('Readable side is not in a state that permits enqueue');
    try {
      readableStreamDefaultControllerEnqueue(readableController, chunk);
    } catch (error) {
      transformStreamErrorWritableAndUnblockWrite(stream, error);
      throw stream.readable.storedError;
    }

    const backpressure = readableStreamDefaultControllerHasBackpressure(readableController);
    if (backpressure !== stream.backpressure) transformStreamSetBackpressure(stream, true);
  }

  function transformStreamDefaultControllerError(controller, e) {
    transformStreamError(controller.stream, e);
  }

  function transformStreamDefaultControllerPerformTransform(controller, chunk) {
    const transformPromise = controller.transformAlgorithm(chunk);
    return performPromiseThen(transformPromise, undefined, controller.onTransformError);
  }

  function transformStreamDefaultControllerTerminate(controller) {
    const stream = controller.stream;
    readableStreamDefaultControllerClose(stream.readable.controller);
    const error = new TypeError_('TransformStream terminated');
    transformStreamErrorWritableAndUnblockWrite(stream, error);
  }

  function transformStreamDefaultSinkWriteAlgorithm(stream, chunk) {
    const controller = stream.controller;
    if (stream.backpressure) {
      const backpressureChangePromise = stream.backpressureChangePromise;
      return performPromiseThen(backpressureChangePromise.promise, () => {
        const writable = stream.writable;
        if (writable.state === 'erroring') throw writable.storedError;
        return adopt(transformStreamDefaultControllerPerformTransform(controller, chunk));
      });
    }

    return transformStreamDefaultControllerPerformTransform(controller, chunk);
  }

  // Calls the cancel algorithm, unless error() or terminate() cleared the algorithms of the controller before the stream is
  // aborted or canceled (e.g. an abort that waits for the write in progress): there is nothing to cancel
  function transformStreamDefaultControllerCancel(controller, reason) {
    return controller.cancelAlgorithm === undefined ? promiseResolvedWith(undefined) : controller.cancelAlgorithm(reason);
  }

  function transformStreamDefaultSinkAbortAlgorithm(stream, reason) {
    const controller = stream.controller;
    if (controller.finishPromise !== undefined) return controller.finishPromise.promise;
    const readable = stream.readable;
    controller.finishPromise = newPromise();
    const cancelPromise = transformStreamDefaultControllerCancel(controller, reason);
    transformStreamDefaultControllerClearAlgorithms(controller);
    uponPromise(cancelPromise, () => {
      if (readable.state === 'errored') {
        rejectPromise(controller.finishPromise, readable.storedError);
      } else {
        readableStreamDefaultControllerError(readable.controller, reason);
        resolvePromise(controller.finishPromise, undefined);
      }
    }, (r) => {
      readableStreamDefaultControllerError(readable.controller, r);
      rejectPromise(controller.finishPromise, r);
    });
    return controller.finishPromise.promise;
  }

  function transformStreamDefaultSinkCloseAlgorithm(stream) {
    const controller = stream.controller;
    if (controller.finishPromise !== undefined) return controller.finishPromise.promise;
    const readable = stream.readable;
    controller.finishPromise = newPromise();
    const flushPromise = controller.flushAlgorithm();
    transformStreamDefaultControllerClearAlgorithms(controller);
    uponPromise(flushPromise, () => {
      if (readable.state === 'errored') {
        rejectPromise(controller.finishPromise, readable.storedError);
      } else {
        readableStreamDefaultControllerClose(readable.controller);
        resolvePromise(controller.finishPromise, undefined);
      }
    }, (r) => {
      readableStreamDefaultControllerError(readable.controller, r);
      rejectPromise(controller.finishPromise, r);
    });
    return controller.finishPromise.promise;
  }

  function transformStreamDefaultSourceCancelAlgorithm(stream, reason) {
    const controller = stream.controller;
    if (controller.finishPromise !== undefined) return controller.finishPromise.promise;
    const writable = stream.writable;
    controller.finishPromise = newPromise();
    const cancelPromise = transformStreamDefaultControllerCancel(controller, reason);
    transformStreamDefaultControllerClearAlgorithms(controller);
    uponPromise(cancelPromise, () => {
      if (writable.state === 'errored') {
        rejectPromise(controller.finishPromise, writable.storedError);
      } else {
        writableStreamDefaultControllerErrorIfNeeded(writable.controller, reason);
        transformStreamUnblockWrite(stream);
        resolvePromise(controller.finishPromise, undefined);
      }
    }, (r) => {
      writableStreamDefaultControllerErrorIfNeeded(writable.controller, r);
      transformStreamUnblockWrite(stream);
      rejectPromise(controller.finishPromise, r);
    });
    return controller.finishPromise.promise;
  }

  function transformStreamDefaultSourcePullAlgorithm(stream) {
    transformStreamSetBackpressure(stream, false);
    return stream.backpressureChangePromise.promise;
  }

  // Creates a TransformStream with the algorithms of another specification (https://streams.spec.whatwg.org/#transformstream-set-up)
  function setUpTransformStream(stream, transformAlgorithm, flushAlgorithm) {
    const startPromise = resolvedDeferred(undefined);
    initializeTransformStream(stream, startPromise, 1, () => 1, 0, () => 1);
    const controller = createObject(stream.realm, 'TransformStreamDefaultController');
    const transformAlgorithmWrapper = (chunk) => {
      try {
        const result = transformAlgorithm(chunk);
        return isObject(result) ? result : promiseResolvedWith(undefined);
      } catch (error) {
        return promiseRejectedWith(error);
      }
    };
    const flushAlgorithmWrapper = () => {
      try {
        flushAlgorithm();
        return promiseResolvedWith(undefined);
      } catch (error) {
        return promiseRejectedWith(error);
      }
    };
    setUpTransformStreamDefaultController(stream, controller, transformAlgorithmWrapper, flushAlgorithmWrapper, () => promiseResolvedWith(undefined));
  }

  // ------------------------------------------------------------------------------------------------------------------
  // TextEncoderStream and TextDecoderStream (https://encoding.spec.whatwg.org/#interface-textdecoderstream)
  // ------------------------------------------------------------------------------------------------------------------

  class TextDecoderStream {
    constructor(label = undefined, options = undefined) {
      label = label === undefined ? 'utf-8' : convertDOMString(label);
      convertDictionary(options, 'options');
      const fatal = convertBoolean(getMember(options, 'fatal'));
      const ignoreBOM = convertBoolean(getMember(options, 'ignoreBOM'));
      const decoder = new TextDecoder_(label, { __proto__: null, fatal, ignoreBOM });
      const record = createRecord(this, 'TextDecoderStream');
      record.decoder = decoder;
      const transform = createObject(record.realm, 'TransformStream');
      setUpTransformStream(transform, (chunk) => {
        // https://encoding.spec.whatwg.org/#decode-and-enqueue-a-chunk
        if (getViewKind(chunk) === undefined) {
          try {
            arrayBufferByteLengthOf(chunk);
          } catch {
            if (!isSharedArrayBuffer(chunk)) throw new TypeError_('The chunk is not an ArrayBuffer or an ArrayBufferView');
          }
        }

        const output = apply(textDecoderDecode, decoder, [chunk, { __proto__: null, stream: true }]);
        if (output !== '') transformStreamDefaultControllerEnqueue(transform.controller, output);
      }, () => {
        // https://encoding.spec.whatwg.org/#flush-and-enqueue
        const output = apply(textDecoderDecode, decoder, noArguments);
        if (output !== '') transformStreamDefaultControllerEnqueue(transform.controller, output);
      });
      record.transform = transform;
    }

    get encoding() { return apply(textDecoderEncoding, thisRecord(this, 'TextDecoderStream').decoder, noArguments); }

    get fatal() { return apply(textDecoderFatal, thisRecord(this, 'TextDecoderStream').decoder, noArguments); }

    get ignoreBOM() { return apply(textDecoderIgnoreBOM, thisRecord(this, 'TextDecoderStream').decoder, noArguments); }

    get readable() { return thisRecord(this, 'TextDecoderStream').transform.readable.object; }

    get writable() { return thisRecord(this, 'TextDecoderStream').transform.writable.object; }
  }

  defineInterface(TextDecoderStream, 'TextDecoderStream');

  class TextEncoderStream {
    constructor() {
      const record = createRecord(this, 'TextEncoderStream');
      record.leadingSurrogate = null;
      const transform = createObject(record.realm, 'TransformStream');
      setUpTransformStream(transform, (chunk) => {
        // https://encoding.spec.whatwg.org/#encode-and-enqueue-a-chunk
        let input = convertDOMString(chunk);
        if (input === '') return;

        // A leading surrogate at the end of the chunk is kept for the next chunk, which may start with its trailing surrogate
        if (record.leadingSurrogate !== null) input = record.leadingSurrogate + input;
        record.leadingSurrogate = null;
        const last = apply(StringPrototypeCharCodeAt, input, [input.length - 1]);
        if (last >= 0xD800 && last <= 0xDBFF) {
          record.leadingSurrogate = input[input.length - 1];
          input = apply(stringSlice, input, [0, -1]);
        }

        if (input !== '') transformStreamDefaultControllerEnqueue(transform.controller, hooks.utf8Encode(input));
      }, () => {
        // https://encoding.spec.whatwg.org/#encode-and-flush
        if (record.leadingSurrogate !== null) transformStreamDefaultControllerEnqueue(transform.controller, hooks.utf8Encode('\uFFFD'));
      });
      record.transform = transform;
    }

    get encoding() {
      thisRecord(this, 'TextEncoderStream');
      return 'utf-8';
    }

    get readable() { return thisRecord(this, 'TextEncoderStream').transform.readable.object; }

    get writable() { return thisRecord(this, 'TextEncoderStream').transform.writable.object; }
  }

  defineInterface(TextEncoderStream, 'TextEncoderStream');

  // ------------------------------------------------------------------------------------------------------------------
  // CompressionStream and DecompressionStream (https://compression.spec.whatwg.org/): the compression contexts are
  // implemented in .NET (hooks.createCompressionContext)
  // ------------------------------------------------------------------------------------------------------------------

  // CompressionFormat (https://compression.spec.whatwg.org/#enumdef-compressionformat)
  function convertCompressionFormat(value, interfaceName) {
    const format = convertDOMString(value);
    if (format !== 'brotli' && format !== 'deflate' && format !== 'deflate-raw' && format !== 'gzip') {
      throw new TypeError_(`Failed to construct '${interfaceName}': '${format}' is not a valid value for enumeration CompressionFormat`);
    }

    return format;
  }

  // The transform of a CompressionStream or a DecompressionStream: https://compression.spec.whatwg.org/#compress-and-enqueue-a-chunk,
  // https://compression.spec.whatwg.org/#compress-flush-and-enqueue, https://compression.spec.whatwg.org/#decompress-and-enqueue-a-chunk
  // and https://compression.spec.whatwg.org/#decompress-flush-and-enqueue
  function createCompressionTransform(objectRealm, format, decompress) {
    const context = hooks.createCompressionContext(format, decompress);
    const transform = createObject(objectRealm, 'TransformStream');
    const enqueue = (arrays) => {
      for (let i = 0; i < arrays.length; i++) transformStreamDefaultControllerEnqueue(transform.controller, arrays[i]);
    };
    setUpTransformStream(transform, (chunk) => {
      enqueue(context.transform(chunk));
      if (context.hasTrailingInput()) throw new TypeError_('The compressed data is followed by additional data');
    }, () => {
      enqueue(context.flush());
    });
    return transform;
  }

  class CompressionStream {
    constructor(format) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'CompressionStream': 1 argument required");
      format = convertCompressionFormat(format, 'CompressionStream');
      const record = createRecord(this, 'CompressionStream');
      record.transform = createCompressionTransform(record.realm, format, false);
    }

    get readable() { return thisRecord(this, 'CompressionStream').transform.readable.object; }

    get writable() { return thisRecord(this, 'CompressionStream').transform.writable.object; }
  }

  defineInterface(CompressionStream, 'CompressionStream');

  class DecompressionStream {
    constructor(format) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'DecompressionStream': 1 argument required");
      format = convertCompressionFormat(format, 'DecompressionStream');
      const record = createRecord(this, 'DecompressionStream');
      record.transform = createCompressionTransform(record.realm, format, true);
    }

    get readable() { return thisRecord(this, 'DecompressionStream').transform.readable.object; }

    get writable() { return thisRecord(this, 'DecompressionStream').transform.writable.object; }
  }

  defineInterface(DecompressionStream, 'DecompressionStream');

  // ------------------------------------------------------------------------------------------------------------------
  // Blob (https://w3c.github.io/FileAPI/#blob-get-stream)
  // ------------------------------------------------------------------------------------------------------------------

  // The stream of the bytes of a blob, read in chunks of 64 KiB, with byte reading support
  function createBlobStream(bytes) {
    const chunkSize = 65536;
    let position = 0;
    let stream;
    const pullAlgorithm = () => {
      const controller = stream.controller;
      if (position >= getByteLength(bytes)) {
        readableByteStreamControllerClose(controller);
        const byobRequest = readableByteStreamControllerGetBYOBRequest(controller);
        if (byobRequest !== null) readableByteStreamControllerRespond(controller, 0);
        return promiseResolvedWith(undefined);
      }

      const end = MathMin(position + chunkSize, getByteLength(bytes));
      const chunk = new Uint8Array_(end - position);
      apply(typedArraySet, chunk, [new Uint8Array_(getViewBuffer(bytes), getViewByteOffset(bytes) + position, end - position)]);
      position = end;
      readableByteStreamControllerEnqueue(controller, chunk);
      return promiseResolvedWith(undefined);
    };
    stream = createReadableByteStream(realm, () => undefined, pullAlgorithm, () => promiseResolvedWith(undefined));
    return stream.object;
  }

  // A byte stream whose chunks are pulled from the library (the body of a response of fetch() that arrives over time,
  // https://fetch.spec.whatwg.org/#concept-body-stream): pull(onChunk, onError) calls onChunk with the next chunk (a
  // Uint8Array), or with null at the end of the body, or onError with the error of the body; cancel() stops the reading.
  // As the network receives the body in parallel, the next chunk is read ahead while less than 64 KiB are queued: the end
  // or the failure of the body is seen without a pending read (e.g. the closed promise of a reader is rejected).
  function createPullByteStream(pull, cancel) {
    const readAheadSize = 65536;
    let stream;
    let reading = false;
    let pending = null;
    const settlePending = () => {
      if (pending === null) return;
      const deferred = pending;
      pending = null;
      resolvePromise(deferred, undefined);
    };
    const canEnqueue = () => stream.state === 'readable' && !stream.controller.closeRequested;
    const readNext = () => {
      reading = true;
      pull((chunk) => {
        reading = false;
        if (canEnqueue()) {
          const controller = stream.controller;
          try {
            if (chunk === null) {
              readableByteStreamControllerClose(controller);
              const byobRequest = readableByteStreamControllerGetBYOBRequest(controller);
              if (byobRequest !== null) readableByteStreamControllerRespond(controller, 0);
            } else {
              readableByteStreamControllerEnqueue(controller, chunk);
            }
          } catch (e) {
            errorReadableStream(stream, e);
          }
        }

        settlePending();
        if (chunk !== null && canEnqueue() && stream.controller.queueTotalSize < readAheadSize) readNext();
      }, (e) => {
        reading = false;
        errorReadableStream(stream, e);
        settlePending();
      });
    };
    const pullAlgorithm = () => {
      pending = newPromise();
      const promise = pending.promise;
      if (!reading) readNext();
      return promise;
    };
    const cancelAlgorithm = () => {
      cancel();
      return promiseResolvedWith(undefined);
    };
    stream = createReadableByteStream(realm, () => undefined, pullAlgorithm, cancelAlgorithm);
    return stream;
  }

  // https://whatpr.org/html/12758/dynamic-markup-insertion.html#stream-html: the WritableStream of the HTML streaming methods,
  // whose sink is the HTML stream writer of the library (its write(string), close() and abort() functions throw the errors
  // of the parser, e.g. a HierarchyRequestError when the reference child was moved)
  function createHtmlWritableStream(sink) {
    const writeAlgorithm = (chunk) => {
      let string;
      try {
        string = `${chunk}`;
      } catch (e) {
        sink.abort();
        return promiseRejectedWith(e);
      }

      try {
        sink.write(string);
      } catch (e) {
        return promiseRejectedWith(e);
      }

      return promiseResolvedWith(undefined);
    };
    // The close promise settles once the parser stops parsing (after a pending parsing-blocking script)
    const closeAlgorithm = () => {
      try {
        return promiseResolvedWith(adopt(sink.close()));
      } catch (e) {
        return promiseRejectedWith(e);
      }
    };
    const abortAlgorithm = () => {
      sink.abort();
      return promiseResolvedWith(undefined);
    };
    const stream = createWritableStream(realm, () => undefined, writeAlgorithm, closeAlgorithm, abortAlgorithm);

    // The parser errors the stream when the reference child is no longer a child of the target
    sink.setErrorStream((e) => writableStreamDefaultControllerErrorIfNeeded(stream.controller, e));
    return stream.object;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // The streams of the platform objects implemented in .NET (e.g. MediaStreamTrackProcessor.readable,
  // VideoTrackGenerator.writable)
  // ------------------------------------------------------------------------------------------------------------------

  // Calls a function of the library: an exception rejects the returned promise
  // The algorithms of the library return undefined, or a promise when they complete asynchronously (e.g. the writes to a
  // serial port)
  function callPlatformAlgorithm(algorithm, argument) {
    let result;
    try {
      result = algorithm(argument);
    } catch (e) {
      return promiseRejectedWith(e);
    }

    return promiseResolvedWith(adopt(result));
  }

  // A ReadableStream whose underlying source is implemented by the library: source.pull() and source.cancel(reason) are
  // its pull and cancel algorithms. Returns the stream and the functions with which the library enqueues the chunks,
  // closes or errors it (they do nothing once the stream is closed or errored).
  // A readable byte stream (bytes is true) has byte reading support: its chunks are Uint8Array objects, which fill the
  // views of the BYOB readers. cancel(reason) cancels the stream as ReadableStream.prototype.cancel() does (it rejects with
  // a TypeError when the stream is locked).
  function createPlatformReadableStream(source, highWaterMark, bytes) {
    const pull = () => callPlatformAlgorithm(source.pull, undefined);
    const cancel = (reason) => callPlatformAlgorithm(source.cancel, reason);
    const stream = bytes ? createReadableByteStream(realm, () => undefined, pull, cancel) : createReadableStream(realm, () => undefined, pull, cancel, highWaterMark);
    const controller = ObjectCreate(null);
    if (bytes) {
      controller.enqueue = (chunk) => readableByteStreamControllerEnqueue(stream.controller, chunk);
      controller.close = () => readableByteStreamControllerClose(stream.controller);
      controller.error = (e) => readableByteStreamControllerError(stream.controller, e);
    } else {
      controller.enqueue = (chunk) => readableStreamDefaultControllerEnqueue(stream.controller, chunk);
      controller.close = () => readableStreamDefaultControllerClose(stream.controller);
      controller.error = (e) => readableStreamDefaultControllerError(stream.controller, e);
    }

    controller.cancel = (reason) => isReadableStreamLocked(stream) ? promiseRejectedWith(new TypeError_('The stream is locked')) : readableStreamCancel(stream, reason);
    const result = ObjectCreate(null);
    result.stream = stream.object;
    result.controller = controller;
    return result;
  }

  // A WritableStream whose underlying sink is implemented by the library: sink.write(chunk), sink.close() and
  // sink.abort(reason) are its algorithms. Returns the stream and the functions with which the library closes the stream
  // (as WritableStreamDefaultWriter.close() does: after the queued chunks are written) or errors it.
  function createPlatformWritableStream(sink, highWaterMark) {
    const stream = createWritableStream(realm, () => undefined, (chunk) => callPlatformAlgorithm(sink.write, chunk), () => callPlatformAlgorithm(sink.close, undefined), (reason) => callPlatformAlgorithm(sink.abort, reason), highWaterMark);
    const controller = ObjectCreate(null);
    controller.close = () => {
      if (stream.state === 'writable' && !writableStreamCloseQueuedOrInFlight(stream)) setPromiseIsHandledToTrue(writableStreamClose(stream));
    };
    controller.error = (e) => {
      if (stream.state === 'writable') writableStreamDefaultControllerErrorIfNeeded(stream.controller, e);
    };

    // As WritableStream.prototype.abort(): it rejects with a TypeError when the stream is locked
    controller.abort = (reason) => isWritableStreamLocked(stream) ? promiseRejectedWith(new TypeError_('The stream is locked')) : writableStreamAbort(stream, reason);
    const result = ObjectCreate(null);
    result.stream = stream.object;
    result.controller = controller;
    return result;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // The File System Standard: FileSystemWritableFileStream (https://fs.spec.whatwg.org/#api-filesystemwritablefilestream)
  // ------------------------------------------------------------------------------------------------------------------

  // The record of a FileSystemWritableFileStream is a WritableStream record with the sink of the library: its
  // write(type, data, position, size), close() and abort() functions, which throw the errors of the file system
  function thisFileSystemWritableFileStream(object) {
    const stream = getRecord(object, 'WritableStream');
    if (stream === undefined || stream.fileSystemSink === undefined) throw new TypeError_("Illegal invocation: 'this' does not implement interface FileSystemWritableFileStream");
    return stream;
  }

  // unsigned long long (https://webidl.spec.whatwg.org/#es-unsigned-long-long), limited to the safe integers
  function convertUnsignedLongLong(value) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) return 0;
    x = MathTrunc(x) % 18446744073709551616;
    if (x < 0) x += 18446744073709551616;
    return x === 0 ? 0 : x;
  }

  const isBufferSource = (value) => getViewKind(value) !== undefined || isArrayBufferObject(value) || isSharedArrayBuffer(value);

  function isArrayBufferObject(value) {
    try {
      apply(arrayBufferByteLength, value, noArguments);
      return true;
    } catch {
      return false;
    }
  }

  // (BufferSource or Blob or USVString): the objects that are not buffer sources nor blobs are converted to strings
  function convertFileSystemWriteData(sink, value) {
    if (isObject(value) && (isBufferSource(value) || sink.isBlob(value))) return value;
    return `${value}`;
  }

  // https://fs.spec.whatwg.org/#write-a-chunk: converts the chunk to a FileSystemWriteChunkType (a BufferSource, a Blob, a
  // USVString or a WriteParams dictionary), then runs the command in the library (which rejects a command without its
  // member: data is undefined when the member is missing, position and size are null)
  function fileSystemWriteChunk(sink, chunk) {
    let type = 'write';
    let data;
    let position = null;
    let size = null;
    if (chunk === undefined || chunk === null || (isObject(chunk) && !isBufferSource(chunk) && !sink.isBlob(chunk))) {
      // WriteParams: the members are converted in lexicographical order
      const dataValue = getMember(chunk, 'data');
      data = dataValue === undefined || dataValue === null ? dataValue : convertFileSystemWriteData(sink, dataValue);
      const positionValue = getMember(chunk, 'position');
      position = positionValue === undefined || positionValue === null ? null : convertUnsignedLongLong(positionValue);
      const sizeValue = getMember(chunk, 'size');
      size = sizeValue === undefined || sizeValue === null ? null : convertUnsignedLongLong(sizeValue);
      const typeValue = getMember(chunk, 'type');
      if (typeValue === undefined) throw new TypeError_("The 'type' member of WriteParams is required");
      type = `${typeValue}`;
      if (type !== 'write' && type !== 'seek' && type !== 'truncate') throw new TypeError_(`'${type}' is not a valid value of WriteCommandType`);
    } else {
      data = convertFileSystemWriteData(sink, chunk);
    }

    return sink.write(type, data, position, size);
  }

  // "Let writer be the result of getting a writer for this; let result be the result of writing a chunk to writer; release writer"
  function fileSystemWritableFileStreamWrite(stream, chunk) {
    const writer = acquireWritableStreamDefaultWriter(stream);
    const result = writableStreamDefaultWriterWrite(writer, chunk);
    writableStreamDefaultWriterRelease(writer);
    return result;
  }

  class FileSystemWritableFileStream extends WritableStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    // The mode attribute of the locking proposal that Chromium implements (not in the File System Standard yet)
    get mode() { return thisFileSystemWritableFileStream(this).fileSystemSink.mode; }

    write(data) {
      const argumentCount = arguments.length;
      return promiseOperation(() => {
        const stream = thisFileSystemWritableFileStream(this);
        if (argumentCount < 1) throw new TypeError_("Not enough arguments to 'write': 1 argument required, but only 0 present");
        return fileSystemWritableFileStreamWrite(stream, data);
      });
    }

    seek(position) {
      const argumentCount = arguments.length;
      return promiseOperation(() => {
        const stream = thisFileSystemWritableFileStream(this);
        if (argumentCount < 1) throw new TypeError_("Not enough arguments to 'seek': 1 argument required, but only 0 present");
        return fileSystemWritableFileStreamWrite(stream, { __proto__: null, type: 'seek', position: convertUnsignedLongLong(position) });
      });
    }

    truncate(size) {
      const argumentCount = arguments.length;
      return promiseOperation(() => {
        const stream = thisFileSystemWritableFileStream(this);
        if (argumentCount < 1) throw new TypeError_("Not enough arguments to 'truncate': 1 argument required, but only 0 present");
        return fileSystemWritableFileStreamWrite(stream, { __proto__: null, type: 'truncate', size: convertUnsignedLongLong(size) });
      });
    }
  }

  defineInterface(FileSystemWritableFileStream, 'FileSystemWritableFileStream', { constructor: 0 });

  // https://fs.spec.whatwg.org/#create-a-new-filesystemwritablefilestream. As in the browsers, the lock of the file is also
  // released when a write fails: the stream is then errored, and neither its close nor its abort algorithm runs.
  function createFileSystemWritableFileStream(sink) {
    const stream = createRecord(ObjectCreate(FileSystemWritableFileStream.prototype), 'WritableStream', realm);
    initializeWritableStream(stream);
    stream.fileSystemSink = sink;
    const writeAlgorithm = (chunk) => {
      try {
        return performPromiseThen(promiseResolvedWith(adopt(fileSystemWriteChunk(sink, chunk))), undefined, (error) => {
          sink.abort();
          throw error;
        });
      } catch (error) {
        sink.abort();
        return promiseRejectedWith(error);
      }
    };
    const closeAlgorithm = () => {
      try {
        return promiseResolvedWith(adopt(sink.close()));
      } catch (error) {
        return promiseRejectedWith(error);
      }
    };
    const abortAlgorithm = () => {
      sink.abort();
      return promiseResolvedWith(undefined);
    };
    const controller = createObject(realm, 'WritableStreamDefaultController');
    setUpWritableStreamDefaultController(stream, controller, () => undefined, writeAlgorithm, closeAlgorithm, abortAlgorithm, 1, () => 1);
    return stream.object;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WebSocketStream (https://whatpr.org/websockets/48.html#the-websocketstream-interface)
  // ------------------------------------------------------------------------------------------------------------------

  // The readable and the writable of a WebSocketStream, whose source and sink are the connection of the library:
  // source.pull() releases the backpressure (the library then calls enqueue() with the next message), source.cancel(reason)
  // and source.abort(reason) close the connection using the reason, source.write(data) sends a string (a text message) or a
  // Uint8Array (a binary message) and returns a promise fulfilled once it is sent, and source.close() starts the closing
  // handshake and returns a promise fulfilled once the connection is closed. The library calls close(writableError) when
  // the connection is closed cleanly, and error(e) when it is not.
  function createWebSocketStreams(source) {
    const readable = createReadableStream(realm, () => undefined, () => {
      source.pull();
      return promiseResolvedWith(undefined);
    }, (reason) => {
      source.cancel(reason);
      return promiseResolvedWith(undefined);
    });

    // https://whatpr.org/websockets/48.html#write-chunk: a BufferSource is a binary message (the resizable and the shared
    // buffers are not BufferSource values, they are rejected as in Chromium), any other value is converted to a string
    const writeAlgorithm = (chunk) => {
      let data;
      try {
        data = isObject(chunk) && isBufferSource(chunk) ? copyWebSocketMessageBytes(chunk) : `${chunk}`;
      } catch (e) {
        return promiseRejectedWith(e);
      }

      try {
        return promiseResolvedWith(adopt(source.write(data)));
      } catch (e) {
        return promiseRejectedWith(e);
      }
    };
    const closeAlgorithm = () => {
      try {
        return promiseResolvedWith(adopt(source.close()));
      } catch (e) {
        return promiseRejectedWith(e);
      }
    };
    const abortAlgorithm = (reason) => {
      source.abort(reason);
      return promiseResolvedWith(undefined);
    };
    const writable = createWritableStream(realm, () => undefined, writeAlgorithm, closeAlgorithm, abortAlgorithm);

    // The writable is errored after the reactions of the writes that the library has just rejected: a write that was not
    // completed when the connection closed errors the stream with its own error
    const errorWritable = (e) => {
      queueMicrotask(() => writableStreamDefaultControllerErrorIfNeeded(writable.controller, e));
    };
    const controls = ObjectCreate(null);
    controls.readable = readable.object;
    controls.writable = writable.object;
    controls.enqueue = (chunk) => {
      if (readableStreamDefaultControllerCanCloseOrEnqueue(readable.controller)) readableStreamDefaultControllerEnqueue(readable.controller, chunk);
    };
    controls.close = (writableError) => {
      readableStreamDefaultControllerClose(readable.controller);
      errorWritable(writableError);
    };
    controls.error = (e) => {
      errorReadableStream(readable, e);
      errorWritable(e);
    };
    return controls;
  }

  // A copy of the bytes of a BufferSource (not [AllowShared], not [AllowResizable])
  function copyWebSocketMessageBytes(value) {
    if (getViewKind(value) !== undefined) return cloneAsUint8Array(convertArrayBufferView(value, 'The chunk'));
    if (isSharedArrayBuffer(value)) throw new TypeError_('The chunk is a SharedArrayBuffer');
    if (apply(arrayBufferResizable, value, noArguments)) throw new TypeError_('The chunk is a resizable ArrayBuffer');
    return new Uint8Array_(cloneArrayBuffer(value, 0, arrayBufferByteLengthOf(value)));
  }

  // https://w3c.github.io/FileAPI/#dom-blob-textstream
  function createBlobTextStream(bytes) {
    const stream = getRecord(createBlobStream(bytes), 'ReadableStream');
    const decoder = new TextDecoderStream();
    const transform = getRecord(decoder, 'TextDecoderStream').transform;
    const promise = readableStreamPipeTo(stream, transform.writable, false, false, false, undefined);
    setPromiseIsHandledToTrue(promise);
    return transform.readable.object;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // The Fetch Standard (Fetch.js): the bodies of the requests and of the responses
  // ------------------------------------------------------------------------------------------------------------------

  // Reads the chunks of a stream until onChunk returns false or throws. The chunk steps of a queued chunk run synchronously: they
  // continue the loop that made the read request instead of calling it, so the number of queued chunks is not limited by the
  // call stack. Returns the function that continues the reading. The exceptions of onChunk are given to onError, and
  // cancel the stream.
  function readContinuously(reader, onChunk, onEnd, onError) {
    let isReading = false;
    let hasRead = false;
    const readRequest = {
      __proto__: null,
      chunk(chunk) {
        try {
          if (onChunk(chunk) === false) return;
        } catch (e) {
          onError(e);
          setPromiseIsHandledToTrue(readableStreamReaderGenericCancel(reader, e));
          return;
        }

        if (isReading) hasRead = true;
        else read();
      },
      close: onEnd,
      error: onError,
    };
    const read = () => {
      isReading = true;
      do {
        hasRead = false;
        readableStreamDefaultReaderRead(reader, readRequest);
      } while (hasRead);
      isReading = false;
    };
    return read;
  }

  function checkByteChunk(chunk) {
    if (getViewKind(chunk) !== 'Uint8Array') throw new TypeError_('The chunk is not a Uint8Array');
  }

  // https://streams.spec.whatwg.org/#readablestream-read-all-bytes: the chunks must be Uint8Array objects. The steps are
  // callbacks (a promise resolved with the bytes would look up their 'then' property). When asParts is true, the bytes given to
  // successSteps are the list of their consecutive parts, unless their text could exceed the maximum length of a string.
  function readAllBytes(stream, successSteps, failureSteps, asParts) {
    const reader = acquireReadableStreamDefaultReader(stream);
    const parts = createList();
    const partLengths = createList();
    let length = 0;

    // The small chunks are copied to a part of the result, whose size grows, instead of a new object for each one
    const MaxSmallChunkLength = 4096;
    const MaxPartLength = 65536;
    const MaxTextLength = 0x3FFFFFDF;
    let part;
    let partCapacity = 0;
    let partLength = 0;
    const addPart = (bytes, byteLength) => {
      parts[parts.length] = bytes;
      partLengths[partLengths.length] = byteLength;
    };
    const endPart = () => {
      if (partLength > 0) addPart(new Uint8Array_(apply(typedArrayBuffer, part, noArguments), 0, partLength), partLength);
      partCapacity = 0;
      partLength = 0;
    };

    // The buffers of the chunks of a byte stream were transferred by its controller: the page cannot change them. The chunks
    // of the other streams are objects of the page.
    const areChunksOwned = stream.controller.kind === 'ReadableByteStreamController';
    readContinuously(reader, (chunk) => {
      checkByteChunk(chunk);
      const byteLength = apply(typedArrayByteLength, chunk, noArguments);
      if (byteLength > MaxSmallChunkLength) {
        endPart();
        addPart(areChunksOwned ? chunk : new Uint8Array_(chunk), byteLength);
      } else {
        if (part === undefined || partLength + byteLength > partCapacity) {
          endPart();
          partCapacity = MathMin(MathMax(length, byteLength), MaxPartLength);
          part = new Uint8Array_(partCapacity);
        }

        apply(typedArraySet, part, [chunk, partLength]);
        partLength += byteLength;
      }

      length += byteLength;
    }, () => {
      let bytes;
      try {
        endPart();
        if (asParts === true && length <= MaxTextLength) {
          bytes = parts;
        } else {
          bytes = new Uint8Array_(length);
          let offset = 0;
          for (let i = 0; i < parts.length; i++) {
            apply(typedArraySet, bytes, [parts[i], offset]);
            offset += partLengths[i];
          }
        }
      } catch (e) {
        failureSteps(e);
        return;
      }

      successSteps(bytes);
    }, failureSteps)();
  }

  // https://streams.spec.whatwg.org/#readablestream-error
  function errorReadableStream(stream, e) {
    if (stream.state !== 'readable') return;
    if (stream.controller.kind === 'ReadableByteStreamController') {
      readableByteStreamControllerError(stream.controller, e);
    } else {
      readableStreamDefaultControllerError(stream.controller, e);
    }
  }

  // The functions used by the bodies of the Fetch API, on the records of the streams
  const fetchSupport = ObjectCreate(null);
  fetchSupport.getStream = (value) => getRecord(value, 'ReadableStream');
  // The stream of an empty body has nothing to read: it is closed, so that the abort of the fetch does not error it
  fetchSupport.createByteStream = (bytes) => {
    const stream = getRecord(createBlobStream(bytes), 'ReadableStream');
    if (getByteLength(bytes) === 0) readableByteStreamControllerClose(stream.controller);
    return stream;
  };
  fetchSupport.createPullByteStream = createPullByteStream;
  fetchSupport.isLocked = isReadableStreamLocked;
  fetchSupport.isDisturbed = (stream) => stream.disturbed;
  fetchSupport.isReadable = (stream) => stream.state === 'readable';
  fetchSupport.isErrored = (stream) => stream.state === 'errored';
  // Calls the steps once, when a readable stream is closed (or canceled) or errored; undefined removes the steps
  fetchSupport.onSettled = (stream, steps) => { stream.settledSteps = steps; };
  fetchSupport.storedError = (stream) => stream.storedError;
  fetchSupport.cancel = (stream, reason) => { setPromiseIsHandledToTrue(readableStreamCancel(stream, reason)); };
  fetchSupport.tee = (stream) => readableStreamTee(stream, true);
  fetchSupport.readAllBytes = readAllBytes;
  fetchSupport.queueMicrotask = queueMicrotask;

  // Reads the chunks of a stream (the body of a response given by a service worker to a client that reads it as it arrives):
  // onChunk is called with each chunk, then onEnd or onError (or onInvalidChunk, when it is given, for a chunk that is not a
  // Uint8Array: the stream is canceled). When onChunk returns false, the next chunk is read once resume() is called. Returns
  // the cancel() and resume() functions. onPull, when it is given, is called before each call of the pull algorithm.
  fetchSupport.readChunks = (stream, onChunk, onEnd, onError, onInvalidChunk, onPull) => {
    if (onPull !== undefined && stream.controller !== undefined) stream.controller.onPull = onPull;
    const reader = acquireReadableStreamDefaultReader(stream);
    let canceled = false;
    let paused = false;
    let invalidChunk = false;
    const read = readContinuously(reader, (chunk) => {
      if (canceled) return false;
      if (getViewKind(chunk) !== 'Uint8Array') invalidChunk = true;
      checkByteChunk(chunk);
      paused = onChunk(new Uint8Array_(chunk)) === false;
      return !paused;
    }, () => {
      if (!canceled) onEnd();
    }, (e) => {
      if (canceled) return;
      canceled = true;
      if (invalidChunk && onInvalidChunk !== undefined) onInvalidChunk();
      else onError(e);
    });
    read();
    const reading = ObjectCreate(null);
    reading.cancel = () => {
      if (canceled) return;
      canceled = true;
      setPromiseIsHandledToTrue(readableStreamReaderGenericCancel(reader, undefined));
    };
    reading.resume = () => {
      if (canceled || !paused) return;
      paused = false;
      read();
    };
    // 0: the chunks are not read, 1: a chunk is waited for, 2: also the promise of the start or pull algorithm
    reading.getState = () => canceled || paused ? 0 : stream.state === 'readable' && (!stream.controller.started || stream.controller.pulling) ? 2 : 1;
    return reading;
  };
  fetchSupport.error = errorReadableStream;
  fetchSupport.lock = (stream) => { acquireReadableStreamDefaultReader(stream); stream.disturbed = true; };

  // https://fetch.spec.whatwg.org/#dom-body-textstream: the stream piped through a TextDecoderStream
  fetchSupport.textStream = (stream) => {
    const decoder = new TextDecoderStream();
    const transform = getRecord(decoder, 'TextDecoderStream').transform;
    setPromiseIsHandledToTrue(readableStreamPipeTo(stream, transform.writable, false, false, false, undefined));
    return transform.readable.object;
  };
  fetchSupport.emptyStream = () => getRecord(createBlobStream(new Uint8Array_(0)), 'ReadableStream');

  // https://fetch.spec.whatwg.org/#concept-body-clone uses the identity transform to create a proxy
  fetchSupport.createProxy = (stream) => {
    const transform = new TransformStream();
    const transformRecord = getRecord(transform, 'TransformStream');
    const promise = readableStreamPipeTo(stream, transformRecord.writable, false, false, false, undefined);
    setPromiseIsHandledToTrue(promise);
    return transformRecord.readable;
  };

  // ------------------------------------------------------------------------------------------------------------------
  // Transferable streams (https://streams.spec.whatwg.org/#transferrable-streams)
  // ------------------------------------------------------------------------------------------------------------------

  // The message ports of the cross-realm transforms are .NET MessagePort objects, held by opaque handles: the host
  // posts the messages, delivers the message events, and disentangles the ports (hooks.crossRealm)
  const crossRealm = hooks.crossRealm;

  // https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessage
  function packAndPostMessage(port, type, value) {
    const message = ObjectCreate(null);
    message.type = type;
    message.value = value;
    crossRealm.postMessage(port, message);
  }

  // https://streams.spec.whatwg.org/#abstract-opdef-crossrealmtransformsenderror
  function crossRealmTransformSendError(port, error) {
    try { packAndPostMessage(port, 'error', error); } catch { /* The result is discarded */ }
  }

  // https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessagehandlingerror: returns whether the message was posted
  function packAndPostMessageHandlingError(port, type, value) {
    try {
      packAndPostMessage(port, type, value);
      return { __proto__: null, ok: true };
    } catch (error) {
      crossRealmTransformSendError(port, error);
      return { __proto__: null, ok: false, error };
    }
  }

  // https://streams.spec.whatwg.org/#abstract-opdef-setupcrossrealmtransformreadable
  function setUpCrossRealmTransformReadable(stream, port) {
    initializeReadableStream(stream);
    const controller = createObject(stream.realm, 'ReadableStreamDefaultController');
    crossRealm.listen(port, (data) => {
      const type = data.type;
      const value = data.value;
      if (type === 'chunk') {
        readableStreamDefaultControllerEnqueue(controller, value);
      } else if (type === 'close') {
        readableStreamDefaultControllerClose(controller);
        crossRealm.disentangle(port);
      } else if (type === 'error') {
        readableStreamDefaultControllerError(controller, value);
        crossRealm.disentangle(port);
      }
    }, () => {
      const error = crossRealm.dataCloneError('The chunk could not be deserialized');
      crossRealmTransformSendError(port, error);
      readableStreamDefaultControllerError(controller, error);
      crossRealm.disentangle(port);
    });
    const startAlgorithm = () => undefined;
    const pullAlgorithm = () => {
      packAndPostMessage(port, 'pull', undefined);
      return promiseResolvedWith(undefined);
    };
    const cancelAlgorithm = (reason) => {
      const result = packAndPostMessageHandlingError(port, 'error', reason);
      crossRealm.disentangle(port);
      return result.ok ? promiseResolvedWith(undefined) : promiseRejectedWith(result.error);
    };
    setUpReadableStreamDefaultController(stream, controller, startAlgorithm, pullAlgorithm, cancelAlgorithm, 0, () => 1);
  }

  // https://streams.spec.whatwg.org/#abstract-opdef-setupcrossrealmtransformwritable
  function setUpCrossRealmTransformWritable(stream, port) {
    initializeWritableStream(stream);
    const controller = createObject(stream.realm, 'WritableStreamDefaultController');
    let backpressurePromise = newPromise();
    const relieveBackpressure = () => {
      if (backpressurePromise !== undefined) {
        resolvePromise(backpressurePromise, undefined);
        backpressurePromise = undefined;
      }
    };
    crossRealm.listen(port, (data) => {
      const type = data.type;
      const value = data.value;
      if (type === 'pull') {
        relieveBackpressure();
      } else if (type === 'error') {
        writableStreamDefaultControllerErrorIfNeeded(controller, value);
        relieveBackpressure();
      }
    }, () => {
      const error = crossRealm.dataCloneError('The message could not be deserialized');
      crossRealmTransformSendError(port, error);
      writableStreamDefaultControllerErrorIfNeeded(controller, error);
      crossRealm.disentangle(port);
    });
    const startAlgorithm = () => undefined;
    const writeAlgorithm = (chunk) => {
      if (backpressurePromise === undefined) backpressurePromise = resolvedDeferred(undefined);
      return performPromiseThen(backpressurePromise.promise, () => {
        backpressurePromise = newPromise();
        const result = packAndPostMessageHandlingError(port, 'chunk', chunk);
        if (!result.ok) {
          crossRealm.disentangle(port);
          return adopt(promiseRejectedWith(result.error));
        }

        return adopt(promiseResolvedWith(undefined));
      });
    };
    const closeAlgorithm = () => {
      packAndPostMessage(port, 'close', undefined);
      crossRealm.disentangle(port);
      return promiseResolvedWith(undefined);
    };
    const abortAlgorithm = (reason) => {
      const result = packAndPostMessageHandlingError(port, 'error', reason);
      crossRealm.disentangle(port);
      return result.ok ? promiseResolvedWith(undefined) : promiseRejectedWith(result.error);
    };
    setUpWritableStreamDefaultController(stream, controller, startAlgorithm, writeAlgorithm, closeAlgorithm, abortAlgorithm, 1, () => 1);
  }

  // The functions used by the structured clone of the realm (WebIdlRealm.StructuredClone.cs). The transferable streams
  // are the ReadableStream, WritableStream and TransformStream objects (not a FileSystemWritableFileStream, whose
  // interface is not [Transferable]).
  const transferSupport = ObjectCreate(null);
  transferSupport.isTransferable = (value) => {
    const record = apply(weakMapGet, internals, [value]);
    if (record === undefined) return false;
    if (record.kind === 'WritableStream') return record.fileSystemSink === undefined;
    return record.kind === 'ReadableStream' || record.kind === 'TransformStream';
  };

  // The checks of the transfer steps (the stream is not locked), before any object is transferred
  transferSupport.validate = (value) => {
    const record = apply(weakMapGet, internals, [value]);
    const locked = record.kind === 'ReadableStream' ? isReadableStreamLocked(record)
      : record.kind === 'WritableStream' ? isWritableStreamLocked(record)
      : isReadableStreamLocked(record.readable) || isWritableStreamLocked(record.writable);
    if (locked) throw crossRealm.dataCloneError(`A locked ${record.kind} could not be transferred`);
  };

  // https://streams.spec.whatwg.org/#rs-transfer: the stream is piped to a cross-realm writable stream; returns the
  // handle of the transferred port
  function transferReadableStream(stream) {
    const ports = crossRealm.createChannel();
    const port = ports[0];
    const writable = createObject(realm, 'WritableStream');
    setUpCrossRealmTransformWritable(writable, port);
    setPromiseIsHandledToTrue(readableStreamPipeTo(stream, writable, false, false, false, undefined, true));
    return ports[1];
  }

  // https://streams.spec.whatwg.org/#ws-transfer: a cross-realm readable stream is piped to the stream
  function transferWritableStream(stream) {
    const ports = crossRealm.createChannel();
    const port = ports[0];
    const readable = createObject(realm, 'ReadableStream');
    setUpCrossRealmTransformReadable(readable, port);
    setPromiseIsHandledToTrue(readableStreamPipeTo(readable, stream, false, false, false, undefined, true));
    return ports[1];
  }

  // The transfer steps: returns the data from which the transfer-receiving steps create the stream
  transferSupport.transfer = (value) => {
    const record = apply(weakMapGet, internals, [value]);
    transferSupport.validate(value);
    if (record.kind === 'ReadableStream') return transferReadableStream(record);
    if (record.kind === 'WritableStream') return transferWritableStream(record);

    // https://streams.spec.whatwg.org/#ts-transfer
    const data = ObjectCreate(null);
    data.readable = transferReadableStream(record.readable);
    data.writable = transferWritableStream(record.writable);
    return data;
  };

  // The transfer-receiving steps (https://streams.spec.whatwg.org/#rs-transfer, #ws-transfer, #ts-transfer): the stream
  // is created in this realm
  function receiveReadableStream(data) {
    const stream = createObject(realm, 'ReadableStream');
    setUpCrossRealmTransformReadable(stream, crossRealm.receivePort(data));
    return stream;
  }

  function receiveWritableStream(data) {
    const stream = createObject(realm, 'WritableStream');
    setUpCrossRealmTransformWritable(stream, crossRealm.receivePort(data));
    return stream;
  }

  transferSupport.receive = (kind, data) => {
    if (kind === 'ReadableStream') return receiveReadableStream(data).object;
    if (kind === 'WritableStream') return receiveWritableStream(data).object;
    const stream = createObject(realm, 'TransformStream');
    stream.readable = receiveReadableStream(data.readable);
    stream.writable = receiveWritableStream(data.writable);
    stream.backpressure = undefined;
    stream.backpressureChangePromise = undefined;
    stream.controller = undefined;
    return stream.object;
  };

  const realm = {
    __proto__: null,
    ReadableStream,
    ReadableStreamDefaultReader,
    ReadableStreamBYOBReader,
    ReadableStreamDefaultController,
    ReadableByteStreamController,
    ReadableStreamBYOBRequest,
    WritableStream,
    WritableStreamDefaultWriter,
    WritableStreamDefaultController,
    TransformStream,
    TransformStreamDefaultController,
    ReadableStreamAsyncIteratorPrototype,
    AbortController: AbortController_,
  };

  // ------------------------------------------------------------------------------------------------------------------
  // WebTransport (https://w3c.github.io/webtransport/)
  // ------------------------------------------------------------------------------------------------------------------

  // The network side is the library (hooks.webTransport): it establishes the session through the DocumentLoader, and
  // calls the callbacks given to its functions from a task of the event loop of the global object. The handles of the
  // sessions and of the streams are opaque objects of the library.
  const wtHooks = hooks.webTransport;

  // The defaults of the user agent for the queues of datagrams (https://w3c.github.io/webtransport/#datagram-duplex-stream-create)
  const defaultIncomingDatagramsHighWaterMark = 1024;
  const defaultOutgoingDatagramsHighWaterMark = 1024;

  const isWebTransportError = (value) => isObject(value) && wtHooks.isWebTransportError(value);

  // The application error code of a WebTransportError given to abort() or cancel(): its streamErrorCode, or 0
  const streamErrorCodeOf = (reason) => isWebTransportError(reason) ? (wtHooks.streamErrorCodeOf(reason) ?? 0) : 0;

  // [EnforceRange] unsigned short? (https://webidl.spec.whatwg.org/#es-unsigned-short)
  function convertEnforceRangeUnsignedShort(value, context) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) throw new TypeError_(`${context} is not a finite number`);
    x = MathTrunc(x);
    if (x < 0 || x > 65535) throw new TypeError_(`${context} is outside the range of an unsigned short`);
    return x === 0 ? 0 : x;
  }

  // long long (https://webidl.spec.whatwg.org/#es-long-long), limited to the safe integers
  function convertLongLong(value) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) return 0;
    x = MathTrunc(x);
    return x === 0 ? 0 : x;
  }

  // unsigned long (https://webidl.spec.whatwg.org/#es-unsigned-long)
  function convertUnsignedLong(value) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) return 0;
    x = MathTrunc(x) % 4294967296;
    if (x < 0) x += 4294967296;
    return x === 0 ? 0 : x;
  }

  function convertEnum(value, values, context) {
    const string = `${value}`;
    for (let i = 0; i < values.length; i++) {
      if (values[i] === string) return string;
    }

    throw new TypeError_(`'${string}' is not a valid value of ${context}`);
  }

  // A copy of the bytes of a BufferSource (the chunks of the send streams and of the datagrams)
  function copyBufferSourceBytes(value, context) {
    if (!isObject(value) || !isBufferSource(value)) throw new TypeError_(`${context} is not a BufferSource`);
    return copyWebSocketMessageBytes(value);
  }

  // Runs a step of a promise-returning operation: an exception rejects the promise
  function rejectedOperation(error) {
    return promiseRejectedWith(error);
  }

  const invalidStateError = (message) => wtHooks.domException(message, 'InvalidStateError');
  const sessionError = (message) => wtHooks.webTransportError(message, 'session', null);

  function thisWebTransport(object) {
    return thisRecord(object, 'WebTransport');
  }

  // WebTransportSendGroup (https://w3c.github.io/webtransport/#sendgroup)
  class WebTransportSendGroup {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    getStats() {
      return promiseOperation(() => {
        const group = thisRecord(this, 'WebTransportSendGroup');
        let bytesWritten = 0;
        let bytesSent = 0;
        let bytesAcknowledged = 0;
        const streams = setToList(group.streams);
        for (let i = 0; i < streams.length; i++) {
          const send = streams[i].webTransportSend;
          bytesWritten += send.bytesWritten;
          bytesSent += send.bytesSent;
          bytesAcknowledged += send.bytesAcknowledged;
        }

        return promiseResolvedWith({ bytesWritten, bytesSent, bytesAcknowledged });
      });
    }
  }

  defineInterface(WebTransportSendGroup, 'WebTransportSendGroup', { constructor: 0 });

  function convertSendGroup(transport, value, context) {
    if (value === undefined || value === null) return null;
    const group = getRecord(value, 'WebTransportSendGroup');
    if (group === undefined) throw new TypeError_(`${context} is not a WebTransportSendGroup`);
    return group;
  }

  // ---------------------------------------------------------------------------
  // WebTransportSendStream (https://w3c.github.io/webtransport/#send-stream)
  // ---------------------------------------------------------------------------

  function thisSendStream(object) {
    const stream = getRecord(object, 'WritableStream');
    if (stream === undefined || stream.webTransportSend === undefined) throw new TypeError_("Illegal invocation: 'this' does not implement interface WebTransportSendStream");
    return stream;
  }

  class WebTransportSendStream extends WritableStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get sendGroup() {
      const group = thisSendStream(this).webTransportSend.sendGroup;
      return group === null ? null : group;
    }

    set sendGroup(value) {
      const stream = thisSendStream(this);
      const send = stream.webTransportSend;
      const group = convertSendGroup(send.transport, value, "The value of 'sendGroup'");
      if (group !== null && group.transport !== send.transport) throw invalidStateError('The send group belongs to another WebTransport');
      if (send.sendGroup !== null) deleteFromSet(getRecord(send.sendGroup, 'WebTransportSendGroup').streams, stream);
      send.sendGroup = group === null ? null : group.object;
      if (group !== null) addToSet(group.streams, stream);
    }

    get sendOrder() { return thisSendStream(this).webTransportSend.sendOrder; }

    set sendOrder(value) {
      const send = thisSendStream(this).webTransportSend;
      send.sendOrder = convertLongLong(value);
      if (send.handle !== null) send.handle.setSendOrder(send.sendOrder);
    }

    getStats() {
      return promiseOperation(() => {
        const send = thisSendStream(this).webTransportSend;
        return promiseResolvedWith({ bytesWritten: send.bytesWritten, bytesSent: send.bytesSent, bytesAcknowledged: send.bytesAcknowledged });
      });
    }

    getWriter() {
      const stream = thisSendStream(this);
      const writer = createRecord(ObjectCreate(WebTransportWriter.prototype), 'WritableStreamDefaultWriter', realm);
      setUpWritableStreamDefaultWriter(writer, stream);
      return writer.object;
    }
  }

  defineInterface(WebTransportSendStream, 'WebTransportSendStream', { constructor: 0 });

  // WebTransportWriter (https://w3c.github.io/webtransport/#web-transport-writer-interface): atomicWrite() writes a
  // chunk that is sent entirely or not at all; commit() makes the pending atomic writes visible. The library sends each
  // chunk as a whole, so an atomic write is a write.
  class WebTransportWriter extends WritableStreamDefaultWriter {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    atomicWrite(chunk = undefined) {
      return promiseOperation(() => {
        const writer = thisRecord(this, 'WritableStreamDefaultWriter');
        if (writer.stream === undefined) return promiseRejectedWith(new TypeError_('The writer is released'));
        return writableStreamDefaultWriterWrite(writer, chunk);
      });
    }

    commit() {
      thisRecord(this, 'WritableStreamDefaultWriter');
    }
  }

  defineInterface(WebTransportWriter, 'WebTransportWriter', { constructor: 0 });

  // https://w3c.github.io/webtransport/#webtransportsendstream-create
  function createWebTransportSendStream(transport, handle, sendGroup, sendOrder) {
    const stream = createRecord(ObjectCreate(WebTransportSendStream.prototype), 'WritableStream', realm);
    initializeWritableStream(stream);
    const send = ObjectCreate(null);
    send.transport = transport;
    send.handle = handle;
    send.sendGroup = sendGroup === null ? null : sendGroup.object;
    send.sendOrder = sendOrder;
    send.bytesWritten = 0;
    send.bytesSent = 0;
    send.bytesAcknowledged = 0;
    send.pendingOperation = null;
    send.abortReason = undefined;
    send.closed = false;
    stream.webTransportSend = send;
    if (sendGroup !== null) addToSet(sendGroup.streams, stream);
    handle.setSendOrder(sendOrder);

    // https://w3c.github.io/webtransport/#webtransportsendstream-write
    const writeAlgorithm = (chunk) => {
      let bytes;
      try {
        bytes = copyBufferSourceBytes(chunk, 'The chunk');
      } catch (e) {
        return promiseRejectedWith(e);
      }

      const deferred = newPromise();
      send.pendingOperation = deferred;
      const byteLength = getByteLength(bytes);
      send.bytesWritten += byteLength;
      handle.write(bytes, (error) => {
        if (send.pendingOperation === deferred) send.pendingOperation = null;
        if (error === null) {
          send.bytesSent += byteLength;
          send.bytesAcknowledged += byteLength;
          resolvePromise(deferred, undefined);
        } else {
          rejectPromise(deferred, send.abortReason !== undefined ? send.abortReason : error);
        }
      });
      return deferred.promise;
    };

    // https://w3c.github.io/webtransport/#webtransportsendstream-close: sends the end of the stream (FIN)
    const closeAlgorithm = () => {
      const deferred = newPromise();
      send.pendingOperation = deferred;
      handle.finish((error) => {
        if (send.pendingOperation === deferred) send.pendingOperation = null;
        removeSendStream(transport, stream);
        if (error === null) {
          resolvePromise(deferred, undefined);
        } else {
          rejectPromise(deferred, send.abortReason !== undefined ? send.abortReason : error);
        }
      });
      return deferred.promise;
    };

    // https://w3c.github.io/webtransport/#webtransportsendstream-abort: sends RESET_STREAM with the code of the reason
    const abortAlgorithm = (reason) => {
      const pending = send.pendingOperation;
      send.pendingOperation = null;
      if (pending !== null) rejectPromise(pending, reason);
      removeSendStream(transport, stream);
      handle.abortWrite(streamErrorCodeOf(reason));
      return promiseResolvedWith(undefined);
    };

    const controller = createObject(realm, 'WritableStreamDefaultController');
    setUpWritableStreamDefaultController(stream, controller, () => undefined, writeAlgorithm, closeAlgorithm, abortAlgorithm, 1, () => 1);
    addToSet(transport.sendStreams, stream);

    // abort() while a write or the close is in flight: the abort algorithm only runs once it completes, so the stream is
    // reset at once (the controller's signal is aborted synchronously), which fails the operation in flight
    addAbortAlgorithm(apply(abortControllerSignal, controller.abortController, noArguments), () => {
      const reason = apply(abortSignalReason, apply(abortControllerSignal, controller.abortController, noArguments), noArguments);
      send.abortReason = reason;
      if (send.pendingOperation === null) return;
      handle.abortWrite(streamErrorCodeOf(reason));
    });

    // STOP_SENDING from the server (https://w3c.github.io/webtransport/#send-stream-receive-stop-sending): the stream is
    // errored with a WebTransportError with the code of the server
    handle.onStopSending((code) => {
      if (!isInSet(transport.sendStreams, stream)) return;
      removeSendStream(transport, stream);
      const error = wtHooks.webTransportError('The server stopped reading the stream', 'stream', code);
      const pending = send.pendingOperation;
      send.pendingOperation = null;
      if (pending !== null) rejectPromise(pending, error);
      writableStreamDefaultControllerErrorIfNeeded(stream.controller, error);
    });
    return stream;
  }

  function removeSendStream(transport, stream) {
    deleteFromSet(transport.sendStreams, stream);
  }

  // ---------------------------------------------------------------------------
  // WebTransportReceiveStream (https://w3c.github.io/webtransport/#receive-stream)
  // ---------------------------------------------------------------------------

  function thisReceiveStream(object) {
    const stream = getRecord(object, 'ReadableStream');
    if (stream === undefined || stream.webTransportReceive === undefined) throw new TypeError_("Illegal invocation: 'this' does not implement interface WebTransportReceiveStream");
    return stream;
  }

  class WebTransportReceiveStream extends ReadableStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    getStats() {
      return promiseOperation(() => {
        const stream = thisReceiveStream(this);
        return promiseResolvedWith({ bytesReceived: stream.webTransportReceive.bytesReceived, bytesRead: webTransportBytesRead(stream) });
      });
    }
  }

  defineInterface(WebTransportReceiveStream, 'WebTransportReceiveStream', { constructor: 0 });

  // https://w3c.github.io/webtransport/#webtransportreceivestream-create: a readable byte stream. One chunk is read ahead
  // from the library, so a RESET_STREAM of the server errors the stream even when the page does not read it
  function createWebTransportReceiveStream(transport, handle) {
    const stream = createRecord(ObjectCreate(WebTransportReceiveStream.prototype), 'ReadableStream', realm);
    initializeReadableStream(stream);
    const receive = ObjectCreate(null);
    receive.transport = transport;
    receive.handle = handle;
    receive.bytesReceived = 0;
    receive.buffer = new List();
    receive.bufferedBytes = 0;
    receive.endOfStream = false;
    receive.reading = false;
    receive.pullPending = false;
    stream.webTransportReceive = receive;

    const readAhead = () => {
      if (receive.reading || receive.endOfStream || receive.buffer.size > 0 || stream.state !== 'readable') return;
      receive.reading = true;
      handle.read((chunk, error) => {
        receive.reading = false;
        if (stream.state !== 'readable') return;
        if (error !== null) {
          // RESET_STREAM from the server (https://w3c.github.io/webtransport/#receive-stream-receive-reset-stream): the
          // data that was not read is discarded
          deleteFromSet(transport.receiveStreams, stream);
          receive.buffer = new List();
          receive.bufferedBytes = 0;
          errorReadableStream(stream, error);
          return;
        }

        if (chunk === null) {
          receive.endOfStream = true;
        } else {
          const byteLength = getByteLength(chunk);
          receive.bytesReceived += byteLength;
          receive.bufferedBytes += byteLength;
          receive.buffer.append(chunk);
        }

        deliver();
      });
    };

    const deliver = () => {
      if (!receive.pullPending || stream.state !== 'readable' || stream.controller.closeRequested) return;
      const controller = stream.controller;
      try {
        if (receive.buffer.size > 0) {
          receive.pullPending = false;
          const chunk = receive.buffer.shift();
          receive.bufferedBytes -= getByteLength(chunk);
          readableByteStreamControllerEnqueue(controller, chunk);
        } else if (receive.endOfStream) {
          receive.pullPending = false;
          deleteFromSet(transport.receiveStreams, stream);
          closeByteStream(stream);
        }
      } catch (e) {
        errorReadableStream(stream, e);
      }

      readAhead();
    };

    const pullAlgorithm = () => {
      receive.pullPending = true;
      deliver();
      return promiseResolvedWith(undefined);
    };

    // https://w3c.github.io/webtransport/#webtransportreceivestream-cancel: sends STOP_SENDING with the code of the reason
    const cancelAlgorithm = (reason) => {
      deleteFromSet(transport.receiveStreams, stream);
      receive.buffer = new List();
      receive.bufferedBytes = 0;
      handle.abortRead(streamErrorCodeOf(reason));
      return promiseResolvedWith(undefined);
    };

    const controller = createObject(realm, 'ReadableByteStreamController');
    setUpReadableByteStreamController(stream, controller, () => undefined, pullAlgorithm, cancelAlgorithm, 0, undefined);
    addToSet(transport.receiveStreams, stream);
    readAhead();
    return stream;
  }

  // The bytes read by the page: the bytes received, without the ones read ahead or queued in the stream
  function webTransportBytesRead(stream) {
    const receive = stream.webTransportReceive;
    if (receive.bytesReadAtCancel !== undefined) return receive.bytesReadAtCancel;
    const queued = stream.controller === undefined ? 0 : stream.controller.queueTotalSize ?? 0;
    return MathMax(0, receive.bytesReceived - receive.bufferedBytes - queued);
  }

  // Closes a readable byte stream, and answers its pending BYOB read with 0 bytes
  function closeByteStream(stream) {
    const controller = stream.controller;
    if (controller.closeRequested || stream.state !== 'readable') return;
    readableByteStreamControllerClose(controller);
    const byobRequest = readableByteStreamControllerGetBYOBRequest(controller);
    if (byobRequest !== null) readableByteStreamControllerRespond(controller, 0);
  }

  // ---------------------------------------------------------------------------
  // WebTransportBidirectionalStream (https://w3c.github.io/webtransport/#bidirectional-stream)
  // ---------------------------------------------------------------------------

  class WebTransportBidirectionalStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get readable() { return thisRecord(this, 'WebTransportBidirectionalStream').readable.object; }

    get writable() { return thisRecord(this, 'WebTransportBidirectionalStream').writable.object; }
  }

  defineInterface(WebTransportBidirectionalStream, 'WebTransportBidirectionalStream', { constructor: 0 });

  function createWebTransportBidirectionalStream(transport, handle, sendGroup, sendOrder) {
    const stream = createRecord(ObjectCreate(WebTransportBidirectionalStream.prototype), 'WebTransportBidirectionalStream', realm);
    stream.readable = createWebTransportReceiveStream(transport, handle);
    stream.writable = createWebTransportSendStream(transport, handle, sendGroup, sendOrder);
    return stream;
  }

  // ---------------------------------------------------------------------------
  // Datagrams (https://w3c.github.io/webtransport/#duplex-stream)
  // ---------------------------------------------------------------------------

  function thisDatagramsWritable(object) {
    const stream = getRecord(object, 'WritableStream');
    if (stream === undefined || stream.webTransportDatagrams === undefined) throw new TypeError_("Illegal invocation: 'this' does not implement interface WebTransportDatagramsWritable");
    return stream;
  }

  class WebTransportDatagramsWritable extends WritableStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get sendGroup() { return thisDatagramsWritable(this).webTransportDatagrams.sendGroup; }

    set sendGroup(value) {
      const writable = thisDatagramsWritable(this).webTransportDatagrams;
      const group = convertSendGroup(writable.transport, value, "The value of 'sendGroup'");
      if (group !== null && group.transport !== writable.transport) throw invalidStateError('The send group belongs to another WebTransport');
      writable.sendGroup = group === null ? null : group.object;
    }

    get sendOrder() { return thisDatagramsWritable(this).webTransportDatagrams.sendOrder; }

    set sendOrder(value) { thisDatagramsWritable(this).webTransportDatagrams.sendOrder = convertLongLong(value); }
  }

  defineInterface(WebTransportDatagramsWritable, 'WebTransportDatagramsWritable', { constructor: 0 });

  class WebTransportDatagramDuplexStream {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    createWritable(options = undefined) {
      const duplex = thisRecord(this, 'WebTransportDatagramDuplexStream');
      const transport = duplex.transport;
      convertDictionary(options, "Failed to execute 'createWritable' on 'WebTransportDatagramDuplexStream': The options");
      const sendGroupValue = getMember(options, 'sendGroup');
      const sendOrderValue = getMember(options, 'sendOrder');
      const sendGroup = convertSendGroup(transport, sendGroupValue, "The 'sendGroup' member of WebTransportSendOptions");
      const sendOrder = sendOrderValue === undefined ? 0 : convertLongLong(sendOrderValue);
      if (sendGroup !== null && sendGroup.transport !== transport) throw new TypeError_('The send group belongs to another WebTransport');
      if (transport.state === 'closed' || transport.state === 'failed') throw invalidStateError('The WebTransport is closed');
      return createDatagramsWritable(transport, sendGroup, sendOrder).object;
    }

    get readable() { return thisRecord(this, 'WebTransportDatagramDuplexStream').readable.object; }

    get maxDatagramSize() {
      const transport = thisRecord(this, 'WebTransportDatagramDuplexStream').transport;
      return transport.session === null ? 1024 : transport.session.maxDatagramSize();
    }

    get incomingMaxAge() {
      const age = thisRecord(this, 'WebTransportDatagramDuplexStream').incomingMaxAge;
      return age === 0 ? null : age;
    }

    set incomingMaxAge(value) { thisRecord(this, 'WebTransportDatagramDuplexStream').incomingMaxAge = convertMaxAge(value); }

    get outgoingMaxAge() {
      const age = thisRecord(this, 'WebTransportDatagramDuplexStream').outgoingMaxAge;
      return age === 0 ? null : age;
    }

    set outgoingMaxAge(value) { thisRecord(this, 'WebTransportDatagramDuplexStream').outgoingMaxAge = convertMaxAge(value); }

    get incomingMaxBufferedDatagrams() { return thisRecord(this, 'WebTransportDatagramDuplexStream').incomingHighWaterMark; }

    set incomingMaxBufferedDatagrams(value) {
      const duplex = thisRecord(this, 'WebTransportDatagramDuplexStream');
      duplex.incomingHighWaterMark = MathMax(1, convertUnsignedLong(value));
      trimIncomingDatagrams(duplex);
    }

    get outgoingMaxBufferedDatagrams() { return thisRecord(this, 'WebTransportDatagramDuplexStream').outgoingHighWaterMark; }

    set outgoingMaxBufferedDatagrams(value) {
      thisRecord(this, 'WebTransportDatagramDuplexStream').outgoingHighWaterMark = MathMax(1, convertUnsignedLong(value));
    }
  }

  defineInterface(WebTransportDatagramDuplexStream, 'WebTransportDatagramDuplexStream', { createWritable: 0 });


  // unrestricted double?: null or 0 is no maximum age, a negative value or NaN is a RangeError
  function convertMaxAge(value) {
    if (value === null || value === undefined) return 0;
    const x = +value;
    if (NumberIsNaN(x) || x < 0) throw new RangeError_('The maximum age must be a positive number');
    return x;
  }

  // https://w3c.github.io/webtransport/#datagram-duplex-stream-create
  function createDatagramDuplexStream(transport, readableType) {
    const duplex = createRecord(ObjectCreate(WebTransportDatagramDuplexStream.prototype), 'WebTransportDatagramDuplexStream', realm);
    duplex.transport = transport;
    duplex.incomingQueue = new List();
    duplex.incomingHighWaterMark = defaultIncomingDatagramsHighWaterMark;
    duplex.outgoingHighWaterMark = defaultOutgoingDatagramsHighWaterMark;
    duplex.incomingMaxAge = 0;
    duplex.outgoingMaxAge = 0;
    duplex.outgoingQueue = new List();
    duplex.sending = false;
    duplex.pullPending = false;
    duplex.droppedIncoming = 0;
    duplex.expiredIncoming = 0;
    duplex.expiredOutgoing = 0;
    duplex.lostOutgoing = 0;
    duplex.writables = createList();

    // https://w3c.github.io/webtransport/#datagrams-pull: a datagram is delivered when the queue of the readable asks for one
    const pullAlgorithm = () => {
      duplex.pullPending = true;
      deliverIncomingDatagram(duplex);
      return promiseResolvedWith(undefined);
    };
    const cancelAlgorithm = () => promiseResolvedWith(undefined);
    if (readableType === 'bytes') {
      duplex.readable = createReadableByteStream(realm, () => undefined, pullAlgorithm, cancelAlgorithm);
    } else {
      duplex.readable = createReadableStream(realm, () => undefined, pullAlgorithm, cancelAlgorithm, 0);
    }

    return duplex;
  }

  // A datagram received from the server (https://w3c.github.io/webtransport/#receive-a-datagram)
  function receiveDatagram(duplex, bytes) {
    const datagram = ObjectCreate(null);
    datagram.bytes = bytes;
    datagram.timestamp = DateNow();
    duplex.incomingQueue.append(datagram);
    trimIncomingDatagrams(duplex);
    deliverIncomingDatagram(duplex);
  }

  // The oldest datagrams are dropped beyond incomingMaxBufferedDatagrams
  function trimIncomingDatagrams(duplex) {
    while (duplex.incomingQueue.size > duplex.incomingHighWaterMark) {
      duplex.incomingQueue.shift();
      duplex.droppedIncoming++;
    }
  }

  function deliverIncomingDatagram(duplex) {
    if (!duplex.pullPending) return;
    const stream = duplex.readable;
    if (stream.state !== 'readable') return;
    while (duplex.incomingQueue.size > 0) {
      const datagram = duplex.incomingQueue.shift();
      if (duplex.incomingMaxAge > 0 && DateNow() - datagram.timestamp > duplex.incomingMaxAge) {
        duplex.expiredIncoming++;
        continue;
      }

      duplex.pullPending = false;
      try {
        if (stream.controller.kind === 'ReadableByteStreamController') {
          // A datagram is not split: a BYOB view smaller than the datagram is an error (https://w3c.github.io/webtransport/#datagrams-pull)
          const byobRequest = readableByteStreamControllerGetBYOBRequest(stream.controller);
          if (byobRequest !== null && getViewByteLength(byobRequest.view) < getByteLength(datagram.bytes)) {
            errorReadableStream(stream, new RangeError_('The buffer is smaller than the datagram'));
            return;
          }

          readableByteStreamControllerEnqueue(stream.controller, datagram.bytes);
        } else {
          readableStreamDefaultControllerEnqueue(stream.controller, datagram.bytes);
        }
      } catch (e) {
        errorReadableStream(stream, e);
      }

      return;
    }
  }

  // https://w3c.github.io/webtransport/#datagrams-createwritable
  function createDatagramsWritable(transport, sendGroup, sendOrder) {
    const duplex = transport.datagrams;
    const stream = createRecord(ObjectCreate(WebTransportDatagramsWritable.prototype), 'WritableStream', realm);
    initializeWritableStream(stream);
    const writable = ObjectCreate(null);
    writable.transport = transport;
    writable.sendGroup = sendGroup === null ? null : sendGroup.object;
    writable.sendOrder = sendOrder;
    stream.webTransportDatagrams = writable;

    // https://w3c.github.io/webtransport/#datagrams-write: a datagram larger than maxDatagramSize is dropped; the promise
    // is resolved once the datagram is sent, or at once while the queue is below outgoingMaxBufferedDatagrams
    const writeAlgorithm = (chunk) => {
      let bytes;
      try {
        bytes = copyBufferSourceBytes(chunk, 'The datagram');
      } catch (e) {
        return promiseRejectedWith(e);
      }

      if (transport.session !== null && getByteLength(bytes) > transport.session.maxDatagramSize()) return promiseResolvedWith(undefined);
      const deferred = newPromise();
      const datagram = ObjectCreate(null);
      datagram.bytes = bytes;
      datagram.timestamp = DateNow();
      datagram.promise = deferred;
      duplex.outgoingQueue.append(datagram);
      if (duplex.outgoingQueue.size < duplex.outgoingHighWaterMark) resolvePromise(deferred, undefined);
      sendOutgoingDatagrams(transport);
      return deferred.promise;
    };
    const closeAlgorithm = () => promiseResolvedWith(undefined);
    const abortAlgorithm = () => promiseResolvedWith(undefined);
    const controller = createObject(realm, 'WritableStreamDefaultController');
    setUpWritableStreamDefaultController(stream, controller, () => undefined, writeAlgorithm, closeAlgorithm, abortAlgorithm, 1, () => 1);
    duplex.writables[duplex.writables.length] = stream;
    return stream;
  }

  // Sends the queued datagrams one at a time once the session is established (https://w3c.github.io/webtransport/#datagrams-send)
  function sendOutgoingDatagrams(transport) {
    const duplex = transport.datagrams;
    if (duplex.sending || transport.state !== 'connected' && transport.state !== 'draining') return;
    while (duplex.outgoingQueue.size > 0) {
      const datagram = duplex.outgoingQueue.peek();
      if (duplex.outgoingMaxAge > 0 && DateNow() - datagram.timestamp > duplex.outgoingMaxAge) {
        duplex.outgoingQueue.shift();
        duplex.expiredOutgoing++;
        resolvePromise(datagram.promise, undefined);
        continue;
      }

      // The datagram stays in the queue (it counts for outgoingMaxBufferedDatagrams) until it is sent
      duplex.sending = true;
      transport.session.sendDatagram(datagram.bytes, (sent) => {
        duplex.sending = false;
        if (duplex.outgoingQueue.size > 0 && duplex.outgoingQueue.peek() === datagram) duplex.outgoingQueue.shift();
        if (!sent) duplex.lostOutgoing++;
        resolvePromise(datagram.promise, undefined);
        sendOutgoingDatagrams(transport);
      });
      return;
    }
  }

  // ---------------------------------------------------------------------------
  // WebTransport (https://w3c.github.io/webtransport/#web-transport)
  // ---------------------------------------------------------------------------

  const congestionControlValues = ['default', 'throughput', 'low-latency'];

  // https://w3c.github.io/webtransport/#dom-webtransportoptions-protocols: a non-empty sf-string of printable ASCII, at
  // most 512 bytes
  function isValidProtocol(protocol) {
    if (protocol.length === 0 || protocol.length > 512) return false;
    for (let i = 0; i < protocol.length; i++) {
      const c = apply(StringPrototypeCharCodeAt, protocol, [i]);
      if (c < 0x20 || c > 0x7e) return false;
    }

    return true;
  }


  function convertStringSequence(value, context) {
    if (value === undefined) return createList();
    if (!isObject(value)) throw new TypeError_(`${context} is not iterable`);
    const iteratorMethod = value[SymbolIterator];
    if (typeof iteratorMethod !== 'function') throw new TypeError_(`${context} is not iterable`);
    const result = createList();
    for (const item of { [SymbolIterator]: () => apply(iteratorMethod, value, noArguments) }) {
      result[result.length] = `${item}`;
    }

    return result;
  }

  function convertHashSequence(value, context) {
    if (value === undefined) return createList();
    if (!isObject(value)) throw new TypeError_(`${context} is not iterable`);
    const iteratorMethod = value[SymbolIterator];
    if (typeof iteratorMethod !== 'function') throw new TypeError_(`${context} is not iterable`);
    const result = createList();
    for (const item of { [SymbolIterator]: () => apply(iteratorMethod, value, noArguments) }) {
      convertDictionary(item, 'A WebTransportHash');
      const algorithmValue = getMember(item, 'algorithm');
      if (algorithmValue === undefined) throw new TypeError_("The 'algorithm' member of WebTransportHash is required");
      const algorithm = `${algorithmValue}`;
      const hashValue = getMember(item, 'value');
      if (hashValue === undefined) throw new TypeError_("The 'value' member of WebTransportHash is required");
      if (!isObject(hashValue) || !isBufferSource(hashValue)) throw new TypeError_("The 'value' member of WebTransportHash is not a BufferSource");
      const hash = ObjectCreate(null);
      hash.algorithm = algorithm;
      hash.value = copyWebSocketMessageBytes(hashValue);
      result[result.length] = hash;
    }

    return result;
  }

  class WebTransport {
    constructor(url, options = undefined) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'WebTransport': 1 argument required, but only 0 present");

      // The arguments are converted first (USVString, then the WebTransportOptions dictionary in the lexicographical
      // order of its members)
      const urlString = wtHooks.toUsvString(url);
      convertDictionary(options, "Failed to construct 'WebTransport': The options");
      const allowPooling = !!getMember(options, 'allowPooling');
      const anticipatedBidiValue = getMember(options, 'anticipatedConcurrentIncomingBidirectionalStreams');
      const anticipatedBidi = anticipatedBidiValue === undefined || anticipatedBidiValue === null ? null : convertEnforceRangeUnsignedShort(anticipatedBidiValue, "The 'anticipatedConcurrentIncomingBidirectionalStreams' member of WebTransportOptions");
      const anticipatedUniValue = getMember(options, 'anticipatedConcurrentIncomingUnidirectionalStreams');
      const anticipatedUni = anticipatedUniValue === undefined || anticipatedUniValue === null ? null : convertEnforceRangeUnsignedShort(anticipatedUniValue, "The 'anticipatedConcurrentIncomingUnidirectionalStreams' member of WebTransportOptions");
      const congestionControlValue = getMember(options, 'congestionControl');
      const congestionControl = congestionControlValue === undefined ? 'default' : convertEnum(congestionControlValue, congestionControlValues, 'WebTransportCongestionControl');
      const datagramsReadableTypeValue = getMember(options, 'datagramsReadableType');
      const datagramsReadableType = datagramsReadableTypeValue === undefined ? undefined : convertEnum(datagramsReadableTypeValue, ['bytes'], 'ReadableStreamType');
      const headersValue = getMember(options, 'headers');
      const headers = wtHooks.normalizeHeaders(headersValue);
      const protocols = convertStringSequence(getMember(options, 'protocols'), "The 'protocols' member of WebTransportOptions");
      const requireUnreliable = !!getMember(options, 'requireUnreliable');
      const serverCertificateHashes = convertHashSequence(getMember(options, 'serverCertificateHashes'), "The 'serverCertificateHashes' member of WebTransportOptions");

      // Steps 1 to 5: the URL is an https: URL without fragment, parsed with the API base URL
      const parsed = wtHooks.parseUrl(urlString);
      if (parsed === null) throw wtHooks.domException(`'${urlString}' is not a valid URL`, 'SyntaxError');
      if (parsed.scheme !== 'https') throw wtHooks.domException(`The URL scheme must be 'https', not '${parsed.scheme}'`, 'SyntaxError');
      if (parsed.hasFragment) throw wtHooks.domException('The URL must not have a fragment', 'SyntaxError');

      // Steps 6 to 9: the certificate hashes require a dedicated connection
      if (allowPooling && serverCertificateHashes.length > 0) throw wtHooks.domException('serverCertificateHashes cannot be used with allowPooling', 'NotSupportedError');

      // Step 14: the protocols are distinct valid sf-strings
      for (let i = 0; i < protocols.length; i++) {
        if (!isValidProtocol(protocols[i])) throw wtHooks.domException(`'${protocols[i]}' is not a valid protocol`, 'SyntaxError');
        for (let j = 0; j < i; j++) {
          if (protocols[j] === protocols[i]) throw wtHooks.domException(`The protocol '${protocols[i]}' is listed twice`, 'SyntaxError');
        }
      }

      const transport = createRecord(this, 'WebTransport');
      transport.state = 'connecting';
      transport.session = null;
      transport.sendStreams = new Set_();
      transport.receiveStreams = new Set_();
      transport.ready = newPromise();
      transport.closed = newPromise();
      transport.draining = newPromise();
      transport.reliability = 'pending';
      transport.congestionControl = congestionControl;
      transport.anticipatedUni = anticipatedUni;
      transport.anticipatedBidi = anticipatedBidi;
      transport.protocols = protocols;
      transport.protocol = '';
      transport.responseHeaders = null;
      transport.pendingStreamCreations = new Set_();
      transport.datagrams = createDatagramDuplexStream(transport, datagramsReadableType);
      transport.incomingBidirectional = createIncomingStreams(transport);
      transport.incomingUnidirectional = createIncomingStreams(transport);
      transport.incomingBidirectionalStreams = transport.incomingBidirectional.readable;
      transport.incomingUnidirectionalStreams = transport.incomingUnidirectional.readable;

      // https://w3c.github.io/webtransport/#initialize-webtransport-over-http: the library establishes the session in
      // parallel (after the content security policies and the mixed content checks), and calls the events from tasks
      const request = ObjectCreate(null);
      request.url = parsed.href;
      request.headers = headers;
      request.protocols = protocols;
      request.serverCertificateHashes = serverCertificateHashes;
      request.congestionControl = congestionControl;
      request.allowPooling = allowPooling;
      request.requireUnreliable = requireUnreliable;
      request.anticipatedUni = anticipatedUni;
      request.anticipatedBidi = anticipatedBidi;
      transport.connection = wtHooks.connect(request, createSessionEvents(transport));
    }

    getStats() {
      return promiseOperation(() => {
        const transport = thisWebTransport(this);
        if (transport.state === 'failed') return promiseRejectedWith(invalidStateError('The WebTransport failed'));
        const deferred = newPromise();
        const datagrams = transport.datagrams;
        const complete = (connectionStats) => {
          const stats = connectionStats === null ? {} : connectionStats;
          createDataProperty(stats, 'datagrams', {
            droppedIncoming: datagrams.droppedIncoming,
            expiredIncoming: datagrams.expiredIncoming,
            expiredOutgoing: datagrams.expiredOutgoing,
            lostOutgoing: datagrams.lostOutgoing,
          });
          if (getOwnPropertyDescriptor(stats, 'estimatedSendRate') === undefined) createDataProperty(stats, 'estimatedSendRate', null);
          if (getOwnPropertyDescriptor(stats, 'atSendCapacity') === undefined) createDataProperty(stats, 'atSendCapacity', false);
          resolvePromise(deferred, stats);
        };

        // While connecting, the statistics wait for the session; a session that fails rejects them
        const gather = () => {
          if (transport.state === 'failed') {
            rejectPromise(deferred, invalidStateError('The WebTransport failed'));
          } else if (transport.session === null || transport.state === 'closed') {
            wtHooks.queueTask(() => complete(null));
          } else {
            transport.session.getStats(complete);
          }
        };

        if (transport.state === 'connecting') {
          uponPromise(transport.ready.promise, gather, gather);
        } else {
          gather();
        }

        return deferred.promise;
      });
    }

    // https://w3c.github.io/webtransport/#dom-webtransport-exportkeyingmaterial: MsQuic does not expose the TLS exporter
    exportKeyingMaterial(label, context, outputLength) {
      return promiseOperation(() => {
        thisWebTransport(this);
        if (arguments.length < 3) throw new TypeError_("Failed to execute 'exportKeyingMaterial' on 'WebTransport': 3 arguments required");
        return promiseRejectedWith(wtHooks.domException('Exporting keying material is not supported', 'NotSupportedError'));
      });
    }

    get ready() {
      return promiseOperation(() => thisWebTransport(this).ready.promise);
    }

    get reliability() { return thisWebTransport(this).reliability; }

    get congestionControl() { return thisWebTransport(this).congestionControl; }

    get anticipatedConcurrentIncomingUnidirectionalStreams() { return thisWebTransport(this).anticipatedUni; }

    set anticipatedConcurrentIncomingUnidirectionalStreams(value) {
      const transport = thisWebTransport(this);
      transport.anticipatedUni = value === null ? null : convertEnforceRangeUnsignedShort(value, 'The value');
    }

    get anticipatedConcurrentIncomingBidirectionalStreams() { return thisWebTransport(this).anticipatedBidi; }

    set anticipatedConcurrentIncomingBidirectionalStreams(value) {
      const transport = thisWebTransport(this);
      transport.anticipatedBidi = value === null ? null : convertEnforceRangeUnsignedShort(value, 'The value');
    }

    get responseHeaders() { return thisWebTransport(this).responseHeaders; }

    get protocol() { return thisWebTransport(this).protocol; }

    get closed() {
      return promiseOperation(() => thisWebTransport(this).closed.promise);
    }

    get draining() {
      return promiseOperation(() => thisWebTransport(this).draining.promise);
    }

    // https://w3c.github.io/webtransport/#dom-webtransport-close
    close(closeInfo = undefined) {
      const transport = thisWebTransport(this);
      convertDictionary(closeInfo, "Failed to execute 'close' on 'WebTransport': The closeInfo");
      const closeCodeValue = getMember(closeInfo, 'closeCode');
      const closeCode = closeCodeValue === undefined ? 0 : convertUnsignedLong(closeCodeValue);
      const reasonValue = getMember(closeInfo, 'reason');
      const reasonString = reasonValue === undefined ? '' : wtHooks.toUsvString(reasonValue);
      if (transport.state === 'closed' || transport.state === 'failed') return;
      if (transport.state === 'connecting') {
        const error = wtHooks.webTransportError('The WebTransport was closed before the connection was established', 'session', null);
        transport.connection.abort();
        cleanupWebTransport(transport, error, undefined);
        return;
      }

      // The reason is truncated to 1024 bytes in UTF-8, at a code point boundary
      const reason = wtHooks.truncateReason(reasonString);
      transport.connection.close(closeCode, reason);
      // Step 9: the closed promise gives the reason of the page, not the truncated one
      cleanupWebTransport(transport, wtHooks.domException('The WebTransport is closed', 'AbortError'), { closeCode, reason: reasonString });
    }

    get datagrams() { return thisWebTransport(this).datagrams.object; }

    createBidirectionalStream(options = undefined) {
      return createStream(this, options, true, 'createBidirectionalStream');
    }

    get incomingBidirectionalStreams() { return thisWebTransport(this).incomingBidirectionalStreams.object; }

    createUnidirectionalStream(options = undefined) {
      return createStream(this, options, false, 'createUnidirectionalStream');
    }

    get incomingUnidirectionalStreams() { return thisWebTransport(this).incomingUnidirectionalStreams.object; }

    createSendGroup() {
      const transport = thisWebTransport(this);
      if (transport.state === 'closed' || transport.state === 'failed') throw invalidStateError('The WebTransport is closed');
      const group = createRecord(ObjectCreate(WebTransportSendGroup.prototype), 'WebTransportSendGroup', realm);
      group.transport = transport;
      group.streams = new Set_();
      return group.object;
    }

    // HTTP/2 is not supported: a session always supports datagrams
    static get supportsReliableOnly() { return false; }
  }

  defineInterface(WebTransport, 'WebTransport', { constructor: 1, exportKeyingMaterial: 3 });


  // https://w3c.github.io/webtransport/#dom-webtransport-createbidirectionalstream and createUnidirectionalStream
  function createStream(object, options, bidirectional, name) {
    return promiseOperation(() => {
      const transport = thisWebTransport(object);
      convertDictionary(options, `Failed to execute '${name}' on 'WebTransport': The options`);
      const sendGroup = convertSendGroup(transport, getMember(options, 'sendGroup'), "The 'sendGroup' member of WebTransportSendStreamOptions");
      const sendOrderValue = getMember(options, 'sendOrder');
      const sendOrder = sendOrderValue === undefined ? 0 : convertLongLong(sendOrderValue);
      const waitUntilAvailable = !!getMember(options, 'waitUntilAvailable');
      if (transport.state === 'closed' || transport.state === 'failed') return promiseRejectedWith(invalidStateError('The WebTransport is closed'));
      if (sendGroup !== null && sendGroup.transport !== transport) return promiseRejectedWith(invalidStateError('The send group belongs to another WebTransport'));

      const deferred = newPromise();
      const open = () => {
        if (transport.state !== 'connected' && transport.state !== 'draining') {
          rejectPromise(deferred, invalidStateError('The WebTransport is closed'));
          return;
        }

        addToSet(transport.pendingStreamCreations, deferred);
        transport.session.openStream(bidirectional, waitUntilAvailable, (handle, errorName) => {
          deleteFromSet(transport.pendingStreamCreations, deferred);
          if (handle === null) {
            rejectPromise(deferred, errorName === 'quota' ? wtHooks.domException('The server does not allow more streams', 'QuotaExceededError') : invalidStateError('The WebTransport is closed'));
            return;
          }

          if (transport.state === 'closed' || transport.state === 'failed') {
            handle.abortWrite(0);
            rejectPromise(deferred, invalidStateError('The WebTransport is closed'));
            return;
          }

          const stream = bidirectional ? createWebTransportBidirectionalStream(transport, handle, sendGroup, sendOrder) : createWebTransportSendStream(transport, handle, sendGroup, sendOrder);
          resolvePromise(deferred, stream.object);
        });
      };

      // A stream is created once the session is established
      if (transport.state === 'connecting') {
        uponPromise(transport.ready.promise, open, () => rejectPromise(deferred, invalidStateError('The WebTransport is closed')));
      } else {
        open();
      }

      return deferred.promise;
    });
  }

  // The events of the session, called by the library from tasks of the event loop
  function createSessionEvents(transport) {
    const events = ObjectCreate(null);

    // https://w3c.github.io/webtransport/#initialize-webtransport-over-http, step 12: the session is established
    events.ready = (session, protocol, responseHeaders) => {
      if (transport.state !== 'connecting') return;
      transport.session = session;
      transport.state = 'connected';
      transport.reliability = 'supports-unreliable';

      // The protocol of the server is ignored when the client did not offer it
      let offered = false;
      for (let i = 0; i < transport.protocols.length; i++) {
        if (transport.protocols[i] === protocol) offered = true;
      }

      transport.protocol = offered ? protocol : '';
      transport.responseHeaders = responseHeaders;
      resolvePromise(transport.ready, undefined);
      sendOutgoingDatagrams(transport);
    };

    // The session could not be established, or ended abruptly
    events.failed = (message) => {
      if (transport.state === 'closed' || transport.state === 'failed') return;
      cleanupWebTransport(transport, sessionError(message), undefined);
    };

    // https://w3c.github.io/webtransport/#session-termination: the server closed the session cleanly
    events.closed = (closeCode, reason) => {
      if (transport.state === 'closed' || transport.state === 'failed') return;
      cleanupWebTransport(transport, wtHooks.webTransportError('The session is closed', 'session', null), { closeCode, reason });
    };

    // https://w3c.github.io/webtransport/#session-draining
    events.draining = () => {
      if (transport.state === 'connected') transport.state = 'draining';
      resolvePromise(transport.draining, undefined);
    };

    // A stream opened by the server (https://w3c.github.io/webtransport/#receive-a-stream)
    events.incomingStream = (handle, bidirectional) => {
      if (transport.state !== 'connected' && transport.state !== 'draining') {
        handle.abortRead(0);
        return;
      }

      const incoming = bidirectional ? transport.incomingBidirectional : transport.incomingUnidirectional;
      if (incoming.readable.state !== 'readable') {
        handle.abortRead(0);
        return;
      }

      const item = ObjectCreate(null);
      item.handle = handle;
      item.bidirectional = bidirectional;
      incoming.queue.append(item);
      deliverIncomingStream(transport, incoming);
    };

    events.datagram = (bytes) => {
      if (transport.state === 'connected' || transport.state === 'draining') receiveDatagram(transport.datagrams, bytes);
    };

    return events;
  }

  // The streams opened by the server wait in a queue until the page pulls them
  // (https://w3c.github.io/webtransport/#pullbidirectionalstream): the stream objects are created when they are given
  function createIncomingStreams(transport) {
    const incoming = ObjectCreate(null);
    incoming.queue = new List();
    incoming.pullPending = false;
    incoming.readable = createReadableStream(realm, () => undefined, () => {
      incoming.pullPending = true;
      deliverIncomingStream(transport, incoming);
      return promiseResolvedWith(undefined);
    }, () => {
      while (incoming.queue.size > 0) incoming.queue.shift().handle.abortRead(0);
      return promiseResolvedWith(undefined);
    }, 0);
    return incoming;
  }

  function deliverIncomingStream(transport, incoming) {
    if (!incoming.pullPending || incoming.queue.size === 0) return;
    if (transport.state !== 'connected' && transport.state !== 'draining') return;
    const readable = incoming.readable;
    if (readable.state !== 'readable' || !readableStreamDefaultControllerCanCloseOrEnqueue(readable.controller)) return;
    incoming.pullPending = false;
    const item = incoming.queue.shift();
    const stream = item.bidirectional ? createWebTransportBidirectionalStream(transport, item.handle, null, 0) : createWebTransportReceiveStream(transport, item.handle);
    readableStreamDefaultControllerEnqueue(readable.controller, stream.object);
  }

  // https://w3c.github.io/webtransport/#webtransport-cleanup
  function cleanupWebTransport(transport, error, closeInfo) {
    const incomingQueues = [transport.incomingBidirectional.queue, transport.incomingUnidirectional.queue];
    for (let i = 0; i < incomingQueues.length; i++) {
      while (incomingQueues[i].size > 0) incomingQueues[i].shift().handle.abortRead(0);
    }

    const sendStreams = setToList(transport.sendStreams);
    const receiveStreams = setToList(transport.receiveStreams);
    clearSet(transport.sendStreams);
    clearSet(transport.receiveStreams);
    transport.state = closeInfo === undefined ? 'failed' : 'closed';
    for (let i = 0; i < sendStreams.length; i++) {
      const stream = sendStreams[i];
      const send = stream.webTransportSend;
      const pending = send.pendingOperation;
      send.pendingOperation = null;
      if (pending !== null) rejectPromise(pending, error);
      if (stream.state === 'writable') writableStreamDefaultControllerErrorIfNeeded(stream.controller, error);
    }

    for (let i = 0; i < receiveStreams.length; i++) {
      errorReadableStream(receiveStreams[i], error);
    }

    const pendingStreamCreations = setToList(transport.pendingStreamCreations);
    for (let i = 0; i < pendingStreamCreations.length; i++) {
      rejectPromise(pendingStreamCreations[i], invalidStateError('The WebTransport is closed'));
    }

    clearSet(transport.pendingStreamCreations);
    const datagrams = transport.datagrams;
    while (datagrams.outgoingQueue.size > 0) {
      resolvePromise(datagrams.outgoingQueue.shift().promise, undefined);
    }

    for (let i = 0; i < datagrams.writables.length; i++) {
      const writable = datagrams.writables[i];
      if (writable.state === 'writable') writableStreamDefaultControllerErrorIfNeeded(writable.controller, error);
    }

    const incomingStreams = [transport.incomingBidirectional.readable, transport.incomingUnidirectional.readable, datagrams.readable];
    if (closeInfo !== undefined) {
      resolvePromise(transport.closed, closeInfo);
      if (transport.ready.state === 'pending') {
        rejectPromise(transport.ready, error);
        setPromiseIsHandledToTrue(transport.ready.promise);
      }

      for (let i = 0; i < incomingStreams.length; i++) {
        const stream = incomingStreams[i];
        if (stream.state !== 'readable') continue;
        if (stream.controller.kind === 'ReadableByteStreamController') {
          closeByteStream(stream);
        } else if (readableStreamDefaultControllerCanCloseOrEnqueue(stream.controller)) {
          readableStreamDefaultControllerClose(stream.controller);
        }
      }
    } else {
      rejectPromise(transport.closed, error);
      setPromiseIsHandledToTrue(transport.closed.promise);
      rejectPromise(transport.ready, error);
      setPromiseIsHandledToTrue(transport.ready.promise);
      for (let i = 0; i < incomingStreams.length; i++) {
        errorReadableStream(incomingStreams[i], error);
      }
    }
  }


  return {
    __proto__: null,
    ReadableStream,
    ReadableStreamDefaultReader,
    ReadableStreamBYOBReader,
    ReadableStreamDefaultController,
    ReadableByteStreamController,
    ReadableStreamBYOBRequest,
    WritableStream,
    WritableStreamDefaultWriter,
    WritableStreamDefaultController,
    TransformStream,
    TransformStreamDefaultController,
    ByteLengthQueuingStrategy,
    CountQueuingStrategy,
    TextEncoderStream,
    TextDecoderStream,
    CompressionStream,
    DecompressionStream,
    createBlobStream,
    createBlobTextStream,
    createHtmlWritableStream,
    createPlatformReadableStream,
    createPlatformWritableStream,
    FileSystemWritableFileStream,
    createFileSystemWritableFileStream,
    createWebSocketStreams,
    WebTransport,
    WebTransportDatagramDuplexStream,
    WebTransportDatagramsWritable,
    WebTransportSendStream,
    WebTransportReceiveStream,
    WebTransportBidirectionalStream,
    WebTransportSendGroup,
    WebTransportWriter,
    fetchSupport,
    transferSupport,
  };
});
