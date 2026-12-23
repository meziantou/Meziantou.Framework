// The Request and Response interfaces and fetch() of the Fetch Standard (https://fetch.spec.whatwg.org/#fetch-api),
// implemented in JavaScript because their bodies are streams (Streams.js). The Headers interface and the fetch algorithm
// (https://fetch.spec.whatwg.org/#fetching: the CORS protocol, the redirects, the network requests) are implemented in
// .NET and given by the hooks of the host.
//
// The script is evaluated once per realm, when one of its interfaces is first used. It is a function called with the
// hooks of the host, and returns the interface objects and fetch(). The internal slots of the objects are stored in
// records (objects without prototype) associated with the objects by a WeakMap shared by the realms of the agent.
(function (hooks) {
  'use strict';

  // ------------------------------------------------------------------------------------------------------------------
  // Intrinsics
  // ------------------------------------------------------------------------------------------------------------------

  // The intrinsics of the realm, read when the realm was created (Intrinsics.js): the page may have patched the global
  // object before this script is evaluated
  const {
    apply, ObjectCreate, defineProperty, getOwnPropertyDescriptor, ownKeys, MathFloor, TypeError_, RangeError_, Promise_, promiseReject, promiseWithResolvers,
    WeakRef_, weakRefDeref, weakMapGet, weakMapSet, SymbolToStringTag, arrayBufferSlice, Uint8Array_, typedArrayName, typedArrayBuffer,
    typedArrayByteOffset, typedArrayByteLength, typedArraySet, dataViewBuffer, dataViewByteOffset, dataViewByteLength,
    arrayBufferByteLength, arrayBufferResizable, JSONParse, JSONStringify, stringToWellFormed, RegExpTest, uncurryThis,
  } = hooks.intrinsics;
  const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
  // %SharedArrayBuffer% (the global object has no SharedArrayBuffer property when the agent cluster is not cross-origin isolated)
  const sharedArrayBufferByteLength = typeof hooks.SharedArrayBuffer === 'function' ? getter(hooks.SharedArrayBuffer.prototype, 'byteLength') : null;

  const { Headers: Headers_, AbortSignal: AbortSignal_, DOMException: DOMException_ } = hooks.interfaces;
  // The original members of the interfaces (not the properties of the prototypes, which the page can replace)
  const {
    'Headers.append': headersAppend, 'AbortSignal.any': abortSignalAny, 'AbortSignal.aborted': abortSignalAborted, 'AbortSignal.reason': abortSignalReason,
    'Blob.type': blobType, 'URLSearchParams.toString': urlSearchParamsToString,
  } = hooks.members;
  const streams = hooks.streams;

  const internals = hooks.internals;
  const getInternals = uncurryThis(weakMapGet);
  const setInternals = uncurryThis(weakMapSet);
  const isObject = (value) => (typeof value === 'object' && value !== null) || typeof value === 'function';

  // Appends a value to an array of this script without [[Set]], which would run a setter of Array.prototype defined by the
  // page (e.g. for the index 0) with the value: the arrays hold the chunks of the body of an opaque response. The descriptor
  // has no prototype, whose get and set members would be read from Object.prototype.
  const append = (list, value) => {
    defineProperty(list, list.length, { __proto__: null, value, writable: true, enumerable: true, configurable: true });
  };

  // Copies a list of this script (e.g. a URL list) by index: a spread would call Array.prototype[Symbol.iterator], which the
  // page may have replaced to yield other values (e.g. the URL of another origin in the URL list of a response)
  const copyList = (list) => {
    const result = [];
    for (let i = 0; i < list.length; i++) {
      append(result, list[i]);
    }

    return result;
  };

  function createRecord(object, kind) {
    const record = ObjectCreate(null);
    record.kind = kind;
    record.object = object;
    record.realm = realm;
    setInternals(internals, object, record);
    return record;
  }

  function getRecord(object, kind) {
    if (!isObject(object)) return undefined;
    const record = getInternals(internals, object);
    return record !== undefined && record.kind === kind ? record : undefined;
  }

  function thisRecord(object, kind) {
    const record = getRecord(object, kind);
    if (record === undefined) throw new TypeError_(`Illegal invocation: 'this' does not implement interface ${kind}`);
    return record;
  }

  const promiseResolvedWith = (value) => new Promise_((resolve) => resolve(value));
  const promiseRejectedWith = (reason) => apply(promiseReject, Promise_, [reason]);

  // A new promise with its resolving functions: { promise, resolve, reject }
  const createPromiseWithResolvers = uncurryThis(promiseWithResolvers);
  const newPromise = () => createPromiseWithResolvers(Promise_);

  // Makes the members of a class follow WebIDL: the operations and the attributes are enumerable, and the class has a @@toStringTag
  function defineInterface(constructor, name, lengths) {
    const prototype = constructor.prototype;
    for (const key of ownKeys(prototype)) {
      if (key === 'constructor') continue;
      const descriptor = getOwnPropertyDescriptor(prototype, key);
      descriptor.enumerable = typeof key === 'string';
      defineProperty(prototype, key, descriptor);
    }

    for (const key of ownKeys(constructor)) {
      if (key === 'length' || key === 'name' || key === 'prototype') continue;
      const descriptor = getOwnPropertyDescriptor(constructor, key);
      descriptor.enumerable = true;
      defineProperty(constructor, key, descriptor);
    }

    if (lengths !== undefined) {
      for (const key of ownKeys(lengths)) {
        const target = key === 'constructor' ? constructor : key[0] === '@' ? constructor[key.substring(1)] : prototype[key];
        defineProperty(target, 'length', { value: lengths[key], writable: false, enumerable: false, configurable: true });
      }
    }

    defineProperty(prototype, SymbolToStringTag, { value: name, writable: false, enumerable: false, configurable: true });
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WebIDL conversions
  // ------------------------------------------------------------------------------------------------------------------

  const convertDOMString = (value) => `${value}`;

  const convertUSVString = (value) => apply(stringToWellFormed, `${value}`, []);

  function convertByteString(value, context) {
    const string = `${value}`;
    for (let i = 0; i < string.length; i++) {
      if (string.charCodeAt(i) > 255) throw new TypeError_(`${context} is not a valid ByteString`);
    }

    return string;
  }

  function convertEnum(value, values, context) {
    const string = `${value}`;
    for (const item of values) {
      if (item === string) return string;
    }

    throw new TypeError_(`The provided value '${string}' is not a valid enum value of type ${context}`);
  }

  function convertUnsignedShort(value) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) return 0;
    x = x < 0 ? -MathFloor(-x) : MathFloor(x);
    x = x % 65536;
    return x < 0 ? x + 65536 : x;
  }

  function convertDictionary(value, context) {
    if (value === undefined || value === null) return undefined;
    if (!isObject(value)) throw new TypeError_(`${context} is not an object`);
    return value;
  }

  const requestCacheValues = ['default', 'no-store', 'reload', 'no-cache', 'force-cache', 'only-if-cached'];
  const requestCredentialsValues = ['omit', 'same-origin', 'include'];
  const requestModeValues = ['navigate', 'same-origin', 'no-cors', 'cors'];
  const requestRedirectValues = ['follow', 'error', 'manual'];
  const requestPriorityValues = ['high', 'low', 'auto'];
  const requestDuplexValues = ['half'];
  const ipAddressSpaceValues = ['public', 'local', 'loopback'];
  const referrerPolicyValues = ['', 'no-referrer', 'no-referrer-when-downgrade', 'same-origin', 'origin', 'strict-origin', 'origin-when-cross-origin', 'strict-origin-when-cross-origin', 'unsafe-url'];

  // https://fetch.spec.whatwg.org/#requestinit: the members are read in lexicographical order
  function convertRequestInit(value) {
    const dictionary = convertDictionary(value, 'RequestInit');
    const init = ObjectCreate(null);
    if (dictionary === undefined) return init;
    let member = dictionary.body;
    if (member !== undefined) init.body = member;
    member = dictionary.cache;
    if (member !== undefined) init.cache = convertEnum(member, requestCacheValues, 'RequestCache');
    member = dictionary.credentials;
    if (member !== undefined) init.credentials = convertEnum(member, requestCredentialsValues, 'RequestCredentials');
    member = dictionary.duplex;
    if (member !== undefined) init.duplex = convertEnum(member, requestDuplexValues, 'RequestDuplex');
    member = dictionary.headers;
    if (member !== undefined) init.headers = convertHeadersInit(member);
    member = dictionary.integrity;
    if (member !== undefined) init.integrity = convertDOMString(member);
    member = dictionary.keepalive;
    if (member !== undefined) init.keepalive = !!member;
    member = dictionary.method;
    if (member !== undefined) init.method = convertByteString(member, 'method');
    member = dictionary.mode;
    if (member !== undefined) init.mode = convertEnum(member, requestModeValues, 'RequestMode');
    member = dictionary.priority;
    if (member !== undefined) init.priority = convertEnum(member, requestPriorityValues, 'RequestPriority');
    member = dictionary.redirect;
    if (member !== undefined) init.redirect = convertEnum(member, requestRedirectValues, 'RequestRedirect');
    member = dictionary.referrer;
    if (member !== undefined) init.referrer = convertUSVString(member);
    member = dictionary.referrerPolicy;
    if (member !== undefined) init.referrerPolicy = convertEnum(member, referrerPolicyValues, 'ReferrerPolicy');
    member = dictionary.signal;
    if (member !== undefined) {
      if (member !== null && !hooks.isAbortSignal(member)) throw new TypeError_("Failed to read the 'signal' property from 'RequestInit': The provided value is not of type 'AbortSignal'");
      init.signal = member;
    }

    if (hooks.localNetworkAccess) {
      member = dictionary.targetAddressSpace;
      if (member !== undefined) init.targetAddressSpace = convertEnum(member, ipAddressSpaceValues, 'IPAddressSpace');
    }

    member = dictionary.window;
    if (member !== undefined) init.window = member;
    return init;
  }

  // https://fetch.spec.whatwg.org/#responseinit
  function convertResponseInit(value) {
    const dictionary = convertDictionary(value, 'ResponseInit');
    const init = ObjectCreate(null);
    init.status = 200;
    init.statusText = '';
    if (dictionary === undefined) return init;
    let member = dictionary.headers;
    if (member !== undefined) init.headers = convertHeadersInit(member);
    member = dictionary.status;
    if (member !== undefined) init.status = convertUnsignedShort(member);
    member = dictionary.statusText;
    if (member !== undefined) init.statusText = convertByteString(member, 'statusText');
    return init;
  }

  // HeadersInit (sequence<sequence<ByteString>> or record<ByteString, ByteString>): converted by the Headers constructor
  function convertHeadersInit(value) {
    if (!isObject(value)) throw new TypeError_('The headers are not an object');
    return new Headers_(value);
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Bodies (https://fetch.spec.whatwg.org/#bodies)
  // ------------------------------------------------------------------------------------------------------------------

  // A body: its stream (the record of a ReadableStream), its source (the bytes, or null for a stream) and its length. The
  // stream of a body whose source is bytes is null until something needs it (see getBodyStream): most of the bodies are read
  // by json(), text()... without their stream, which costs more than a small body. Meanwhile, used is the state of the stream:
  // whether it is disturbed and locked. failRead is the function that fails the reading of the bytes in progress (see readBytes), called by a task.
  // endSteps are called once, when the body is entirely read, canceled or errored (see onBodyEnd).
  function createBody(stream, source, length) {
    const body = ObjectCreate(null);
    body.stream = stream;
    body.source = source;
    body.length = length;
    body.used = false;
    body.failRead = null;
    body.endSteps = null;
    return body;
  }

  // A body whose source is bytes. The bytes are never changed nor given to the page, so several bodies can share them.
  const bodyFromBytes = (bytes) => createBody(null, bytes, bytes.length);

  function getBodyStream(body) {
    if (body.stream === null) {
      body.stream = streams.createByteStream(body.source);
      if (body.used) streams.lock(body.stream);
      if (body.endSteps !== null) observeBodyStream(body);
    }

    return body.stream;
  }

  // Calls the steps when the body is entirely read, canceled or errored. The stream of the body keeps the body alive until then.
  function onBodyEnd(body, steps) {
    body.endSteps = steps;
    if (body.stream !== null) observeBodyStream(body);
  }

  function observeBodyStream(body) {
    if (streams.isReadable(body.stream)) {
      streams.onSettled(body.stream, () => endBody(body));
    } else {
      endBody(body);
    }
  }

  function endBody(body) {
    const steps = body.endSteps;
    if (steps === null) return;
    body.endSteps = null;
    steps();
  }

  const isBodyDisturbed = (body) => body.stream === null ? body.used : streams.isDisturbed(body.stream);
  const isBodyUnusable = (body) => body.stream === null ? body.used : streams.isDisturbed(body.stream) || streams.isLocked(body.stream);

  // Marks the body as read by the library: its stream is disturbed and locked
  function useBody(body) {
    if (body.stream === null) {
      body.used = true;
    } else {
      streams.lock(body.stream);
    }
  }

  // Reads all the bytes of a body that is not unusable, which is then used: a task calls onBytes(bytes, isOwned, state) or onError(error).
  // isOwned is false when the bytes are the source of the body, which must not be changed nor given to the page.
  function readBytes(body, onBytes, onError, state) {
    if (body.stream !== null) {
      streams.readAllBytes(body.stream, (bytes) => hooks.queueTask(() => onBytes(bytes, true, state)), (e) => hooks.queueTask(() => onError(e)));
      return;
    }

    // As with the stream, the bytes are read once the running script ends: the body may be errored before (an aborted fetch)
    body.used = true;
    body.failRead = onError;
    let isRead = false;
    const continueReading = () => {
      if (isRead) {
        onBytes(body.source, false, state);
        return;
      }

      if (body.failRead === null) return;
      body.failRead = null;
      isRead = true;
      endBody(body);
      hooks.queueTask(continueReading);
    };
    streams.queueMicrotask(continueReading);
  }

  // Errors the stream of a body, unless it is entirely read
  function errorBody(body, error) {
    const failRead = body.failRead;
    if (body.stream === null && body.used && failRead === null) return;
    const stream = getBodyStream(body);
    if (streams.isReadable(stream)) streams.error(stream, error);
    if (failRead !== null) {
      body.failRead = null;
      hooks.queueTask(() => failRead(error));
    }
  }

  // The body of a response that arrives over time: its chunks are pulled from the reader of the library (read(callback)
  // gives the next chunk, null at the end, or (undefined, true, aborted) when the body fails; cancel() stops the reading)
  const bodyFromReader = (reader) => createBody(streams.createPullByteStream((onChunk, onError) => {
    reader.read((chunk, failed, aborted) => {
      if (failed) {
        onError(aborted ? new DOMException_('The operation was aborted.', 'AbortError') : new TypeError_('Failed to fetch: the body of the response could not be read'));
      } else {
        onChunk(chunk);
      }
    });
  }, () => reader.cancel()), null, null);

  // The lone surrogates are replaced with U+FFFD
  const utf8Encode = (string) => hooks.utf8Encode(string);

  // The kind of an ArrayBufferView: the name of the typed array, 'DataView', or undefined
  function getViewKind(value) {
    if (!isObject(value)) return undefined;
    const name = apply(typedArrayName, value, []);
    if (name !== undefined) return name;
    try {
      apply(dataViewBuffer, value, []);
      return 'DataView';
    } catch {
      return undefined;
    }
  }

  function isArrayBuffer(value) {
    try {
      apply(arrayBufferByteLength, value, []);
      return true;
    } catch {
      return false;
    }
  }

  function isSharedArrayBuffer(value) {
    if (sharedArrayBufferByteLength === null) return false;
    try {
      apply(sharedArrayBufferByteLength, value, []);
      return true;
    } catch {
      return false;
    }
  }

  // A copy of the bytes of a BufferSource (https://webidl.spec.whatwg.org/#dfn-get-buffer-source-copy)
  function getBufferSourceCopy(value) {
    if (isArrayBuffer(value)) {
      if (apply(arrayBufferResizable, value, [])) throw new TypeError_('The buffer is resizable');
      return new Uint8Array_(apply(arrayBufferSlice, value, [0]));
    }

    const kind = getViewKind(value);
    const isDataView = kind === 'DataView';
    const buffer = apply(isDataView ? dataViewBuffer : typedArrayBuffer, value, []);
    if (isSharedArrayBuffer(buffer)) throw new TypeError_('The buffer is a SharedArrayBuffer');
    if (apply(arrayBufferResizable, buffer, [])) throw new TypeError_('The buffer is resizable');
    const offset = apply(isDataView ? dataViewByteOffset : typedArrayByteOffset, value, []);
    const length = apply(isDataView ? dataViewByteLength : typedArrayByteLength, value, []);
    return new Uint8Array_(apply(arrayBufferSlice, buffer, [offset, offset + length]));
  }

  const isBufferSource = (value) => isArrayBuffer(value) || getViewKind(value) !== undefined;

  // https://fetch.spec.whatwg.org/#concept-bodyinit-extract: returns [body, type]
  function extractBody(object, keepalive) {
    // The checks below are only for the objects
    if (!isObject(object)) return [bodyFromBytes(utf8Encode(`${object}`)), 'text/plain;charset=UTF-8'];

    if (streams.getStream(object) !== undefined) {
      const stream = streams.getStream(object);
      if (keepalive) throw new TypeError_('A keepalive request cannot have a stream body');
      if (streams.isDisturbed(stream) || streams.isLocked(stream)) throw new TypeError_('The stream is disturbed or locked');
      return [createBody(stream, null, null), null];
    }

    if (hooks.isBlob(object)) {
      const bytes = hooks.blobBytes(object);
      const type = apply(blobType, object, []);
      return [bodyFromBytes(bytes), type !== '' ? type : null];
    }

    if (isBufferSource(object)) return [bodyFromBytes(getBufferSourceCopy(object)), null];

    if (hooks.isFormData(object)) {
      const [bytes, type] = hooks.serializeFormData(object);
      return [bodyFromBytes(bytes), type];
    }

    if (hooks.isURLSearchParams(object)) return [bodyFromBytes(utf8Encode(apply(urlSearchParamsToString, object, []))), 'application/x-www-form-urlencoded;charset=UTF-8'];

    return [bodyFromBytes(utf8Encode(`${object}`)), 'text/plain;charset=UTF-8'];
  }

  // https://fetch.spec.whatwg.org/#concept-body-clone
  function cloneBody(body) {
    // The bytes are read by the two bodies: the stream, which nothing got, does not have to be teed
    if (body.stream === null) return createBody(null, body.source, body.length);
    const [out1, out2] = streams.tee(body.stream);
    if (body.endSteps !== null) streams.onSettled(body.stream, undefined);
    body.stream = out1;
    if (body.endSteps !== null) observeBodyStream(body);
    return createBody(out2, body.source, body.length);
  }

  // https://fetch.spec.whatwg.org/#body-unusable
  const isUnusable = (record) => record.body !== null && isBodyUnusable(record.body);

  // https://fetch.spec.whatwg.org/#concept-body-consume-body: the bytes are processed by a task (https://fetch.spec.whatwg.org/#body-fully-read).
  // convert(record, bytes, isOwned) returns the value of the promise.
  function consumeBody(record, convert) {
    const body = record.body;

    // A body whose stream is errored (e.g. an aborted fetch) is rejected with the error, even when it is locked
    if (body !== null && body.stream !== null && streams.isErrored(body.stream)) return record.realm.promiseRejectedWith(streams.storedError(body.stream));
    if (isUnusable(record)) return record.realm.promiseRejectedWith(new TypeError_('The body has already been consumed'));
    const deferred = record.realm.newPromise();
    deferred.record = record;
    deferred.convert = convert;
    if (body === null) {
      resolveWithBody(new Uint8Array_(0), true, deferred);
      return deferred.promise;
    }

    try {
      readBytes(body, resolveWithBody, deferred.reject, deferred);
    } catch (e) {
      deferred.reject(e);
    }

    return deferred.promise;
  }

  function resolveWithBody(bytes, isOwned, deferred) {
    let value;
    try {
      const convert = deferred.convert;
      value = convert(deferred.record, bytes, isOwned);
    } catch (e) {
      deferred.reject(e);
      return;
    }

    deferred.resolve(value);
  }

  const convertToArrayBuffer = (record, bytes, isOwned) => record.realm.toArrayBuffer(bytes, isOwned && record.realm === realm);
  const convertToBlob = (record, bytes) => record.realm.hooks.createBlob(bytes, hooks.extractMimeType(record.headers) ?? '');
  const convertToUint8Array = (record, bytes, isOwned) => record.realm.toUint8Array(bytes, isOwned && record.realm === realm);
  const convertToFormData = (record, bytes) => record.realm.hooks.parseFormData(bytes, hooks.extractMimeType(record.headers));
  const convertToJson = (record, bytes) => JSONParse(utf8Decode(bytes));
  const convertToText = (record, bytes) => utf8Decode(bytes);

  // The bytes in an ArrayBuffer of this realm: the buffer of the bytes when they are owned (nothing else uses them) and fill
  // it, otherwise a copy (the bytes may come from another realm, whose ArrayBuffer would be the species constructor of a slice)
  const toArrayBuffer = (bytes, isOwned) => {
    if (isOwned) {
      const buffer = apply(typedArrayBuffer, bytes, []);
      if (apply(arrayBufferByteLength, buffer, []) === apply(typedArrayByteLength, bytes, [])) return buffer;
    }

    const copy = new Uint8Array_(apply(typedArrayByteLength, bytes, []));
    apply(typedArraySet, copy, [bytes, 0]);
    return apply(typedArrayBuffer, copy, []);
  };

  // https://encoding.spec.whatwg.org/#utf-8-decode
  const utf8Decode = (bytes) => hooks.utf8Decode(bytes);

  // https://fetch.spec.whatwg.org/#body-mixin: the methods are defined on the prototypes of Request and Response
  function defineBodyMixin(constructor, kind) {
    const methods = {
      get body() {
        const record = thisRecord(this, kind);
        return record.body === null ? null : getBodyStream(record.body).object;
      },
      get bodyUsed() {
        const record = thisRecord(this, kind);
        return record.body !== null && isBodyDisturbed(record.body);
      },
      arrayBuffer() {
        try {
          return consumeBody(thisRecord(this, kind), convertToArrayBuffer);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      blob() {
        try {
          return consumeBody(thisRecord(this, kind), convertToBlob);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      bytes() {
        try {
          return consumeBody(thisRecord(this, kind), convertToUint8Array);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      formData() {
        try {
          return consumeBody(thisRecord(this, kind), convertToFormData);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      json() {
        try {
          return consumeBody(thisRecord(this, kind), convertToJson);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      text() {
        try {
          return consumeBody(thisRecord(this, kind), convertToText);
        } catch (e) {
          return promiseRejectedWith(e);
        }
      },
      textStream() {
        const record = thisRecord(this, kind);
        if (isUnusable(record)) throw new TypeError_('The body has already been consumed');
        return streams.textStream(record.body === null ? streams.emptyStream() : getBodyStream(record.body));
      },
    };

    for (const key of ownKeys(methods)) {
      const descriptor = getOwnPropertyDescriptor(methods, key);
      descriptor.enumerable = true;
      defineProperty(constructor.prototype, key, descriptor);
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Request (https://fetch.spec.whatwg.org/#request-class)
  // ------------------------------------------------------------------------------------------------------------------

  // https://fetch.spec.whatwg.org/#concept-request
  function createRequest(url) {
    const request = ObjectCreate(null);
    request.method = 'GET';
    request.urlList = [url];
    request.headerList = [];
    request.unsafeRequest = false;
    request.body = null;
    request.priority = 'auto';
    request.origin = 'client';
    request.referrer = 'client';
    request.referrerPolicy = '';
    request.mode = 'no-cors';
    request.useCorsPreflight = false;
    request.credentials = 'same-origin';
    request.cache = 'default';
    request.redirect = 'follow';
    request.integrity = '';
    request.keepalive = false;
    request.reloadNavigation = false;
    request.historyNavigation = false;
    request.duplex = 'half';

    // https://wicg.github.io/local-network-access/#request-target-ip-address-space: "public" is the value of a request without target
    request.targetAddressSpace = 'public';
    request.blob = null;
    request.destination = '';

    // Whether the URL of the request is potentially dangling markup (the URL record keeps it, its serialization does not)
    request.danglingMarkup = false;

    // The request of a fetch event: the token of the host that keeps its origin, its mode "navigate", the URLs of its
    // redirects and the data of its navigation. The host ignores the origin and the mode "navigate" of a request without
    // token (a request of the page).
    request.fetchEvent = null;
    return request;
  }

  const isToken = (value) => apply(RegExpTest, /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/, [value]);
  const isForbiddenMethod = (method) => apply(RegExpTest, /^(CONNECT|TRACE|TRACK)$/i, [method]);
  const isCorsSafelistedMethod = (method) => method === 'GET' || method === 'HEAD' || method === 'POST';

  function normalizeMethod(method) {
    const upper = method.toUpperCase();
    return upper === 'DELETE' || upper === 'GET' || upper === 'HEAD' || upper === 'OPTIONS' || upper === 'POST' || upper === 'PUT' ? upper : method;
  }

  // Creates the Request object of a request (https://fetch.spec.whatwg.org/#request-create)
  function createRequestObject(objectRealm, request, headers, signal) {
    const object = ObjectCreate(objectRealm.Request.prototype);
    const record = createRecord(object, 'Request');
    record.request = request;
    record.body = request.body;
    record.headers = headers;
    record.signal = signal;
    return object;
  }

  class Request {
    constructor(input, init = undefined) {
      if (arguments.length < 1) throw new TypeError_("Failed to construct 'Request': 1 argument required, but only 0 present.");
      const inputRecord = getRecord(input, 'Request');
      if (inputRecord === undefined) input = convertUSVString(input);
      const initDict = convertRequestInit(init);
      const record = createRecord(this, 'Request');
      let request;
      let fallbackMode = null;
      const origin = hooks.origin();
      let signal = null;

      // Steps 5 and 6
      if (inputRecord === undefined) {
        const parsedUrl = hooks.parseUrl(input);
        if (parsedUrl === null) throw new TypeError_(`Failed to construct 'Request': Invalid URL '${input}'`);
        if (parsedUrl.includesCredentials) throw new TypeError_(`Failed to construct 'Request': The URL '${input}' includes credentials`);
        request = createRequest(parsedUrl.href);
        request.blob = hooks.resolveBlobUrl(parsedUrl.href);
        request.danglingMarkup = parsedUrl.danglingMarkup;
        fallbackMode = 'cors';
      } else {
        request = inputRecord.request;
        signal = inputRecord.signal;
      }

      // Step 12: window
      if (initDict.window !== undefined && initDict.window !== null) throw new TypeError_("Failed to construct 'Request': The 'window' member must be null");

      // Step 12: the new request
      const inputHeaderList = inputRecord === undefined ? [] : hooks.headerList(inputRecord.headers);
      const newRequest = createRequest(request.urlList[request.urlList.length - 1]);
      newRequest.method = request.method;
      newRequest.urlList = copyList(request.urlList);
      newRequest.unsafeRequest = true;
      newRequest.priority = request.priority;
      newRequest.origin = request.origin;
      newRequest.referrer = request.referrer;
      newRequest.referrerPolicy = request.referrerPolicy;
      newRequest.mode = request.mode;
      newRequest.credentials = request.credentials;
      newRequest.cache = request.cache;
      newRequest.redirect = request.redirect;
      newRequest.integrity = request.integrity;
      newRequest.keepalive = request.keepalive;
      newRequest.targetAddressSpace = request.targetAddressSpace;
      newRequest.reloadNavigation = request.reloadNavigation;
      newRequest.historyNavigation = request.historyNavigation;
      newRequest.useCorsPreflight = request.useCorsPreflight;
      newRequest.blob = request.blob;
      newRequest.danglingMarkup = request.danglingMarkup;
      newRequest.fetchEvent = request.fetchEvent;
      request = newRequest;

      // Step 13
      const initIsEmpty = ownKeys(initDict).length === 0;
      if (!initIsEmpty) {
        if (request.mode === 'navigate') request.mode = 'same-origin';
        request.reloadNavigation = false;
        request.historyNavigation = false;
        request.origin = 'client';
        request.referrer = 'client';
        request.referrerPolicy = '';
        request.urlList = [request.urlList[request.urlList.length - 1]];
        request.fetchEvent = null;
      }

      // Step 14: referrer
      if (initDict.referrer !== undefined) {
        const referrer = initDict.referrer;
        if (referrer === '') {
          request.referrer = 'no-referrer';
        } else {
          const parsedReferrer = hooks.parseUrl(referrer);
          if (parsedReferrer === null) throw new TypeError_(`Failed to construct 'Request': Invalid referrer URL '${referrer}'`);
          if (parsedReferrer.href === 'about:client' || parsedReferrer.origin !== origin) {
            request.referrer = 'client';
          } else {
            request.referrer = parsedReferrer.href;
          }
        }
      }

      // Steps 15 to 22
      if (initDict.referrerPolicy !== undefined) request.referrerPolicy = initDict.referrerPolicy;
      const mode = initDict.mode !== undefined ? initDict.mode : fallbackMode;
      if (mode === 'navigate') throw new TypeError_("Failed to construct 'Request': Cannot construct a Request with a RequestInit whose mode member is set as 'navigate'.");
      if (mode !== null) request.mode = mode;
      if (initDict.credentials !== undefined) request.credentials = initDict.credentials;
      if (initDict.cache !== undefined) request.cache = initDict.cache;
      if (request.cache === 'only-if-cached' && request.mode !== 'same-origin') throw new TypeError_("Failed to construct 'Request': 'only-if-cached' can be set only with 'same-origin' mode");
      if (initDict.redirect !== undefined) request.redirect = initDict.redirect;
      if (initDict.integrity !== undefined) request.integrity = initDict.integrity;
      if (initDict.keepalive !== undefined) request.keepalive = initDict.keepalive;
      if (initDict.targetAddressSpace !== undefined) request.targetAddressSpace = initDict.targetAddressSpace;

      // Step 25: method
      if (initDict.method !== undefined) {
        const method = initDict.method;
        if (!isToken(method)) throw new TypeError_(`Failed to construct 'Request': '${method}' is not a valid HTTP method.`);
        if (isForbiddenMethod(method)) throw new TypeError_(`Failed to construct 'Request': '${method}' HTTP method is unsupported.`);
        request.method = normalizeMethod(method);
      }

      // Steps 26 to 30: the signal and the headers
      if (initDict.signal !== undefined) signal = initDict.signal;
      if (initDict.priority !== undefined) request.priority = initDict.priority;
      record.request = request;
      record.signal = apply(abortSignalAny, AbortSignal_, [signal === null ? [] : [signal]]);
      record.headers = hooks.createHeaders(inputHeaderList, 'request');
      if (request.mode === 'no-cors') {
        if (!isCorsSafelistedMethod(request.method)) throw new TypeError_(`Failed to construct 'Request': '${request.method}' is unsupported in no-cors mode.`);
        hooks.setGuard(record.headers, 'request-no-cors');
      }

      if (!initIsEmpty) {
        let headers = inputRecord === undefined ? hooks.createHeaders([], 'none') : hooks.createHeaders(inputHeaderList, 'none');
        if (initDict.headers !== undefined) headers = initDict.headers;
        const headerList = hooks.headerList(headers);
        hooks.clearHeaders(record.headers);
        for (const [name, value] of headerList) apply(headersAppend, record.headers, [name, value]);
      }

      // Steps 33 to 41: the body
      const inputBody = inputRecord === undefined ? null : inputRecord.body;
      if (((initDict.body !== undefined && initDict.body !== null) || inputBody !== null) && (request.method === 'GET' || request.method === 'HEAD')) {
        throw new TypeError_("Failed to construct 'Request': Request with GET/HEAD method cannot have body.");
      }

      let initBody = null;
      if (initDict.body !== undefined && initDict.body !== null) {
        const [body, contentType] = extractBody(initDict.body, request.keepalive);
        initBody = body;
        if (contentType !== null && !hooks.hasHeader(record.headers, 'Content-Type')) apply(headersAppend, record.headers, ['Content-Type', contentType]);
      }

      const inputOrInitBody = initBody !== null ? initBody : inputBody;
      if (inputOrInitBody !== null && inputOrInitBody.source === null) {
        if (initBody !== null && initDict.duplex === undefined) throw new TypeError_("Failed to construct 'Request': The duplex member must be specified for a request with a streaming body");
        if (request.mode !== 'same-origin' && request.mode !== 'cors') throw new TypeError_("Failed to construct 'Request': If request is made from ReadableStream, mode should be \"same-origin\" or \"cors\"");
        request.useCorsPreflight = true;
      }

      let finalBody = inputOrInitBody;
      if (initBody === null && inputBody !== null) {
        if (isUnusable(inputRecord)) throw new TypeError_("Failed to construct 'Request': Cannot construct a Request with a Request object that has already been used.");
        finalBody = proxyBody(inputBody);
      }

      request.body = finalBody;
      record.body = finalBody;
    }

    get method() { return thisRecord(this, 'Request').request.method; }

    get url() { return thisRecord(this, 'Request').request.urlList[0]; }

    get headers() { return thisRecord(this, 'Request').headers; }

    get destination() { return thisRecord(this, 'Request').request.destination; }

    get referrer() {
      const request = thisRecord(this, 'Request').request;
      if (request.referrer === 'no-referrer') return '';
      if (request.referrer === 'client') return 'about:client';
      return request.referrer;
    }

    get referrerPolicy() { return thisRecord(this, 'Request').request.referrerPolicy; }

    get mode() { return thisRecord(this, 'Request').request.mode; }

    get credentials() { return thisRecord(this, 'Request').request.credentials; }

    get cache() { return thisRecord(this, 'Request').request.cache; }

    get redirect() { return thisRecord(this, 'Request').request.redirect; }

    get integrity() { return thisRecord(this, 'Request').request.integrity; }

    get keepalive() { return thisRecord(this, 'Request').request.keepalive; }

    get isReloadNavigation() { return thisRecord(this, 'Request').request.reloadNavigation; }

    get isHistoryNavigation() { return thisRecord(this, 'Request').request.historyNavigation; }

    get signal() { return thisRecord(this, 'Request').signal; }

    get duplex() { thisRecord(this, 'Request'); return 'half'; }

    get targetAddressSpace() { return thisRecord(this, 'Request').request.targetAddressSpace; }

    clone() {
      const record = thisRecord(this, 'Request');
      if (isUnusable(record)) throw new TypeError_("Failed to execute 'clone' on 'Request': Request body is already used");
      const request = record.request;
      const clonedRequest = ObjectCreate(null);
      for (const key of ownKeys(request)) clonedRequest[key] = request[key];
      clonedRequest.urlList = copyList(request.urlList);
      clonedRequest.body = request.body === null ? null : cloneBody(request.body);
      record.body = request.body;
      const headers = hooks.createHeaders(hooks.headerList(record.headers), hooks.getGuard(record.headers));
      const signal = apply(abortSignalAny, AbortSignal_, [[record.signal]]);
      return createRequestObject(record.realm, clonedRequest, headers, signal);
    }
  }

  // The body of a request created from another request: the stream of the other request is piped to a new stream (https://fetch.spec.whatwg.org/#concept-body-clone)
  function proxyBody(body) {
    if (body.source !== null) {
      useBody(body);
      return bodyFromBytes(body.source);
    }

    return createBody(streams.createProxy(body.stream), null, null);
  }

  // The attribute is not exposed when the application disables Local Network Access
  if (!hooks.localNetworkAccess) delete Request.prototype.targetAddressSpace;

  defineInterface(Request, 'Request', { constructor: 1 });
  defineBodyMixin(Request, 'Request');

  // ------------------------------------------------------------------------------------------------------------------
  // Response (https://fetch.spec.whatwg.org/#response-class)
  // ------------------------------------------------------------------------------------------------------------------

  // https://fetch.spec.whatwg.org/#concept-response
  function createResponse() {
    const response = ObjectCreate(null);
    response.type = 'default';
    response.urlList = [];
    response.status = 200;
    response.statusText = '';
    response.body = null;
    // The data of the internal response used by the cross-origin resource policy check of the Cache API
    response.requestIncludesCredentials = true;
    response.crossOriginResourcePolicy = null;
    // The internal response of an opaque response (its status, headers and body), kept for the fetches answered by a service worker
    response.internal = null;
    // The state of the body of the internal response, when it arrives over time (see drainInternalBody), or null
    response.internalBody = null;
    // The headers of the internal response of a CORS response, when the filtered response hides some of them
    response.internalHeaders = null;
    return response;
  }

  function createResponseObject(objectRealm, response, headers) {
    const object = ObjectCreate(objectRealm.Response.prototype);
    const record = createRecord(object, 'Response');
    record.response = response;
    record.body = response.body;
    record.headers = headers;
    return object;
  }

  const isNullBodyStatus = (status) => status === 101 || status === 103 || status === 204 || status === 205 || status === 304;
  const isRedirectStatus = (status) => status === 301 || status === 302 || status === 303 || status === 307 || status === 308;

  // https://fetch.spec.whatwg.org/#initialize-a-response
  function initializeResponse(record, init, bodyWithType) {
    if (init.status < 200 || init.status > 599) throw new RangeError_(`Failed to construct 'Response': The status provided (${init.status}) is outside the range [200, 599].`);

    // https://httpwg.org/specs/rfc9112.html#status.line: reason-phrase = 1*( HTAB / SP / VCHAR / obs-text )
    if (init.statusText !== '' && !apply(RegExpTest, /^[\t\x20-\x7E\x80-\xFF]*$/, [init.statusText])) throw new TypeError_("Failed to construct 'Response': Invalid statusText");
    record.response.status = init.status;
    record.response.statusText = init.statusText;
    if (init.headers !== undefined) {
      for (const [name, value] of hooks.headerList(init.headers)) apply(headersAppend, record.headers, [name, value]);
    }

    if (bodyWithType !== null) {
      if (isNullBodyStatus(record.response.status)) throw new TypeError_("Failed to construct 'Response': Response with null body status cannot have body");
      record.response.body = bodyWithType[0];
      record.body = bodyWithType[0];
      if (bodyWithType[1] !== null && !hooks.hasHeader(record.headers, 'Content-Type')) apply(headersAppend, record.headers, ['Content-Type', bodyWithType[1]]);
    }
  }

  class Response {
    constructor(body = null, init = undefined) {
      const initDict = convertResponseInit(init);
      const record = createRecord(this, 'Response');
      record.response = createResponse();
      record.body = null;
      record.headers = hooks.createHeaders([], 'response');
      const bodyWithType = body === null || body === undefined ? null : extractBody(body, false);
      initializeResponse(record, initDict, bodyWithType);
    }

    static error() {
      const response = createResponse();
      response.type = 'error';
      response.status = 0;
      return createResponseObject(realm, response, hooks.createHeaders([], 'immutable'));
    }

    static redirect(url, status = 302) {
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'redirect' on 'Response': 1 argument required, but only 0 present.");
      url = convertUSVString(url);
      status = convertUnsignedShort(status);
      const parsedUrl = hooks.parseUrl(url);
      if (parsedUrl === null) throw new TypeError_(`Failed to execute 'redirect' on 'Response': Invalid URL '${url}'`);
      if (!isRedirectStatus(status)) throw new RangeError_(`Failed to execute 'redirect' on 'Response': Invalid status code ${status}`);
      const response = createResponse();
      response.status = status;
      return createResponseObject(realm, response, hooks.createHeaders([['Location', parsedUrl.href]], 'immutable'));
    }

    static json(data, init = undefined) {
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'json' on 'Response': 1 argument required, but only 0 present.");
      const initDict = convertResponseInit(init);
      const text = JSONStringify(data);
      if (text === undefined) throw new TypeError_("Failed to execute 'json' on 'Response': The data is not JSON serializable");
      const object = ObjectCreate(realm.Response.prototype);
      const record = createRecord(object, 'Response');
      record.response = createResponse();
      record.body = null;
      record.headers = hooks.createHeaders([], 'response');
      initializeResponse(record, initDict, [bodyFromBytes(utf8Encode(text)), 'application/json']);
      return object;
    }

    get type() { return thisRecord(this, 'Response').response.type; }

    get url() {
      const urlList = thisRecord(this, 'Response').response.urlList;
      if (urlList.length === 0) return '';
      const url = urlList[urlList.length - 1];
      const index = url.indexOf('#');
      return index < 0 ? url : url.substring(0, index);
    }

    get redirected() { return thisRecord(this, 'Response').response.urlList.length > 1; }

    get status() { return thisRecord(this, 'Response').response.status; }

    get ok() {
      const status = thisRecord(this, 'Response').response.status;
      return status >= 200 && status <= 299;
    }

    get statusText() { return thisRecord(this, 'Response').response.statusText; }

    get headers() { return thisRecord(this, 'Response').headers; }

    clone() {
      const record = thisRecord(this, 'Response');
      if (isUnusable(record)) throw new TypeError_("Failed to execute 'clone' on 'Response': Response body is already used");
      const response = record.response;
      const clonedResponse = ObjectCreate(null);
      for (const key of ownKeys(response)) clonedResponse[key] = response[key];
      clonedResponse.urlList = copyList(response.urlList);
      clonedResponse.body = response.body === null ? null : cloneBody(response.body);
      record.body = response.body;
      const headers = hooks.createHeaders(hooks.headerList(record.headers), hooks.getGuard(record.headers));
      return createResponseObject(record.realm, clonedResponse, headers);
    }
  }

  defineInterface(Response, 'Response', { '@redirect': 1, '@json': 1 });
  defineBodyMixin(Response, 'Response');

  // ------------------------------------------------------------------------------------------------------------------
  // fetch() (https://fetch.spec.whatwg.org/#fetch-method)
  // ------------------------------------------------------------------------------------------------------------------

  // The number of bytes of the body of the internal response of an opaque response that are read before something needs
  // it: the reading then waits, as the network buffers of the browsers fill when a body is not read
  const maxBufferedInternalBodyLength = 16 * 1024 * 1024;

  // The body of the internal response of an opaque response that arrives over time: the scripts cannot read it, so it is
  // read in the background, and the body of the internal response is set at its end. The waiters are called once it is
  // read (or failed, e.g. the fetch was aborted), after endSteps. Without waiters, the reading pauses after
  // maxBufferedInternalBodyLength bytes, and the first waiter (e.g. cache.put() or respondWith()) resumes it.
  function drainInternalBody(reader, internal, endSteps) {
    const state = ObjectCreate(null);
    state.done = false;
    state.error = null;
    state.waiters = [];
    let paused = false;
    state.resume = () => {
      if (paused) {
        paused = false;
        readNext();
      }
    };
    const chunks = [];
    let length = 0;
    const finish = (error) => {
      if (error === null) {
        const bytes = new Uint8Array_(length);
        let offset = 0;
        for (let i = 0; i < chunks.length; i++) {
          apply(typedArraySet, bytes, [chunks[i], offset]);
          offset += apply(typedArrayByteLength, chunks[i], []);
        }

        internal.body = bytes;
      }

      state.done = true;
      state.error = error;
      endSteps();
      const waiters = state.waiters;
      state.waiters = [];
      for (let i = 0; i < waiters.length; i++) waiters[i]();
    };
    const readNext = () => reader.read((chunk, failed, aborted) => {
      if (failed) {
        finish(aborted ? new DOMException_('The operation was aborted.', 'AbortError') : new TypeError_('Failed to fetch: the body of the response could not be read'));
      } else if (chunk === null) {
        finish(null);
      } else {
        append(chunks, chunk);
        length += apply(typedArrayByteLength, chunk, []);
        if (length >= maxBufferedInternalBodyLength && state.waiters.length === 0) {
          paused = true;
        } else {
          readNext();
        }
      }
    });
    readNext();
    return state;
  }

  // https://fetch.spec.whatwg.org/#abort-fetch: the promise is null when it is settled, the request when its body was sent, and
  // the body of the response is undefined when there is no response, or when nothing can read the body anymore
  function abortFetch(deferred, request, responseBody, error) {
    if (deferred !== null) deferred.reject(error);
    if (request !== null && request.body !== null && streams.isReadable(getBodyStream(request.body))) streams.cancel(request.body.stream, error);
    if (responseBody !== undefined) errorBody(responseBody, error);
  }

  // The state of a fetch, for the abort algorithm of its signal. The algorithm is removed when the fetch ends (the body of the
  // response is entirely read, canceled or errored): a page can use one signal for all its requests. Until then, the state
  // only keeps what the abort needs: the body of a response that the page dropped without reading it can be collected.
  function createFetchState(deferred, request, signal) {
    const state = ObjectCreate(null);
    state.deferred = deferred;
    state.request = request;
    state.responseBody = null;
    state.controller = null;
    state.aborted = false;
    state.end = hooks.addAbortAlgorithm(signal, () => {
      state.aborted = true;
      const reason = apply(abortSignalReason, signal, []);
      abortFetch(state.deferred, state.request, state.responseBody === null ? undefined : apply(weakRefDeref, state.responseBody, []), reason);
      if (state.controller !== null) state.controller(reason);
    });
    return state;
  }

  // Called when the promise of the fetch is settled with a response whose reader (or null) gives the rest of the body
  function onFetchResponse(state, body, reader) {
    state.deferred = null;
    if (state.request.body === null || state.request.body.source !== null) state.request = null;
    if (reader === null) state.controller = null;
    if (body !== null) {
      state.responseBody = new WeakRef_(body);
      onBodyEnd(body, state.end);
    } else if (reader === null) {
      state.end();
    }
  }

  // The request given to the fetch algorithm of the library
  function serializeRequestForFetch(requestRecord, bodyBytes) {
    const request = requestRecord.request;
    const serialized = ObjectCreate(null);
    serialized.method = request.method;
    serialized.urlList = request.urlList;
    serialized.headers = hooks.headerList(requestRecord.headers);
    serialized.body = bodyBytes;
    serialized.bodyHasSource = request.body === null || request.body.source !== null;
    serialized.mode = request.mode;
    serialized.credentials = request.credentials;
    serialized.cache = request.cache;
    serialized.redirect = request.redirect;
    serialized.referrer = request.referrer;
    serialized.referrerPolicy = request.referrerPolicy;
    serialized.useCorsPreflight = request.useCorsPreflight;
    serialized.keepalive = request.keepalive;
    serialized.targetAddressSpace = request.targetAddressSpace;
    serialized.integrity = request.integrity;
    serialized.blob = request.blob;
    serialized.danglingMarkup = request.danglingMarkup;
    serialized.destination = request.destination;
    serialized.origin = request.origin;
    serialized.fetchEvent = request.fetchEvent;
    return serialized;
  }

  // fetch() is an operation of the global object: 'this' is the global object or undefined (https://webidl.spec.whatwg.org/#dfn-create-operation-function)
  const global = globalThis;
  function fetch(input, init = undefined) {
    const deferred = newPromise();
    let state = null;
    try {
      if (this !== undefined && this !== null && this !== global && !hooks.isWindow(this)) throw new TypeError_("Illegal invocation: 'this' does not implement interface Window");
      if (arguments.length < 1) throw new TypeError_("Failed to execute 'fetch' on 'Window': 1 argument required, but only 0 present.");
      const requestObject = new realm.Request(input, init);
      const requestRecord = getRecord(requestObject, 'Request');
      const request = requestRecord.request;
      const signal = requestRecord.signal;
      if (apply(abortSignalAborted, signal, [])) {
        abortFetch(deferred, request, undefined, apply(abortSignalReason, signal, []));
        return deferred.promise;
      }

      state = createFetchState(deferred, request, signal);
      const start = (bodyBytes) => {
        if (state.aborted) return;
        const serialized = serializeRequestForFetch(requestRecord, bodyBytes);
        state.controller = hooks.fetch(serialized, (response) => {
          if (state.aborted) return;

          // A fetch aborted with its document (e.g. window.stop()) is rejected with an AbortError
          if (response.aborted) {
            state.end();
            abortFetch(deferred, request, undefined, new DOMException_('The operation was aborted.', 'AbortError'));
            return;
          }

          if (response.type === 'error') {
            state.end();
            deferred.reject(new TypeError_('Failed to fetch'));
            return;
          }

          const fetched = createResponse();
          fetched.type = response.type;
          fetched.urlList = response.urlList;
          fetched.status = response.status;
          fetched.statusText = response.statusText;
          fetched.requestIncludesCredentials = response.requestIncludesCredentials;
          fetched.crossOriginResourcePolicy = response.crossOriginResourcePolicy;
          fetched.body = response.bodyReader !== null ? bodyFromReader(response.bodyReader) : response.body === null ? null : bodyFromBytes(response.body);
          fetched.internal = response.internal;
          fetched.internalBody = response.internalBodyReader === null ? null : drainInternalBody(response.internalBodyReader, response.internal, state.end);
          fetched.internalHeaders = response.internalHeaders;
          onFetchResponse(state, fetched.body, response.bodyReader ?? response.internalBodyReader);
          deferred.resolve(createResponseObject(realm, fetched, hooks.createHeaders(response.headers, 'immutable')));
        });
      };

      // The body of the request is read before the request is sent (the requests are not streamed: as with "duplex: 'half'",
      // the response is only received once the body is sent). Only an HTTP(S) request sends its body: the scheme fetch of the
      // other schemes (e.g. a data: URL) ignores it, so a stream that never closes does not stop the fetch.
      const url = request.urlList[0];
      const isHttpRequest = url[0] === 'h' && url[1] === 't' && url[2] === 't' && url[3] === 'p' && (url[4] === ':' || (url[4] === 's' && url[5] === ':'));
      if (request.body === null) {
        start(null);
      } else if (request.body.source === null && !isHttpRequest) {
        start(null);
      } else if (request.body.source !== null) {
        useBody(request.body);
        start(request.body.source);
      } else {
        streams.readAllBytes(request.body.stream, start, (e) => {
          if (state.aborted) return;
          state.end();
          deferred.reject(new TypeError_('Failed to fetch: ' + e));
        });
      }
    } catch (e) {
      if (state !== null) state.end();
      deferred.reject(e);
    }

    return deferred.promise;
  }

  defineProperty(fetch, 'length', { value: 1, writable: false, enumerable: false, configurable: true });

  // ------------------------------------------------------------------------------------------------------------------
  // fetchLater() (https://fetch.spec.whatwg.org/#dom-window-fetchlater)
  // ------------------------------------------------------------------------------------------------------------------

  class FetchLaterResult {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    get activated() { return thisRecord(this, 'FetchLaterResult').deferredFetch.isActivated(); }
  }

  defineInterface(FetchLaterResult, 'FetchLaterResult', { constructor: 0 });

  function fetchLater(input, init = undefined) {
    if (this !== undefined && this !== null && this !== global && !hooks.isWindow(this)) throw new TypeError_("Illegal invocation: 'this' does not implement interface Window");
    if (arguments.length < 1) throw new TypeError_("Failed to execute 'fetchLater' on 'Window': 1 argument required, but only 0 present.");

    // DeferredRequestInit: DOMHighResTimeStamp activateAfter (a double: the values that are not finite are a TypeError)
    let activateAfter = null;
    if (init !== undefined && init !== null) {
      if (!isObject(init)) throw new TypeError_('The init argument is not an object');
      const activateAfterValue = init.activateAfter;
      if (activateAfterValue !== undefined) {
        activateAfter = +activateAfterValue;
        if (activateAfter !== activateAfter || activateAfter === Infinity || activateAfter === -Infinity) throw new TypeError_("The 'activateAfter' member is not a finite number");
      }
    }

    const requestObject = new realm.Request(input, init);
    const requestRecord = getRecord(requestObject, 'Request');
    const request = requestRecord.request;
    const signal = requestRecord.signal;
    if (apply(abortSignalAborted, signal, [])) throw apply(abortSignalReason, signal, []);
    if (activateAfter !== null && activateAfter < 0) throw new RangeError_('The activateAfter option is negative');

    // "If request's body is not null, and request's body length is null, then throw a TypeError": the requests whose
    // body is a ReadableStream object cannot be deferred. The other checks (the document, the URL, the quota) are done by
    // the library, which queues the deferred fetch.
    if (request.body !== null && request.body.source === null) throw new TypeError_('A request whose body is a stream cannot be deferred');
    const deferredFetch = hooks.fetchLater(serializeRequestForFetch(requestRecord, request.body === null ? null : request.body.source), activateAfter, signal);
    const result = ObjectCreate(FetchLaterResult.prototype);
    createRecord(result, 'FetchLaterResult').deferredFetch = deferredFetch;
    return result;
  }

  defineProperty(fetchLater, 'length', { value: 1, writable: false, enumerable: false, configurable: true });

  // ------------------------------------------------------------------------------------------------------------------
  // The internals used by the Cache API (CacheStorage.js): the requests and the responses of the cache entries are
  // serialized as objects ({ method, url, headers... } and { type, status, statusText, headers, urlList, body })
  // ------------------------------------------------------------------------------------------------------------------

  const cacheSupport = ObjectCreate(null);
  cacheSupport.getRequestRecord = (object) => getRecord(object, 'Request');
  cacheSupport.getResponseRecord = (object) => getRecord(object, 'Response');
  cacheSupport.isUnusable = isUnusable;
  cacheSupport.isDisturbedOrLocked = (record) => isUnusable(record);

  // The request of a Request object (the request of a new Request object for a string, which can throw)
  cacheSupport.toRequestRecord = (input) => {
    const record = getRecord(input, 'Request');
    return record !== undefined ? record : getRecord(new realm.Request(input), 'Request');
  };

  cacheSupport.serializeRequest = (record) => {
    const request = record.request;
    const serialized = ObjectCreate(null);
    serialized.method = request.method;
    serialized.url = request.urlList[request.urlList.length - 1];
    serialized.headers = hooks.headerList(record.headers);
    serialized.mode = request.mode;
    serialized.credentials = request.credentials;
    serialized.cache = request.cache;
    serialized.redirect = request.redirect;
    serialized.integrity = request.integrity;
    serialized.referrer = request.referrer;
    serialized.referrerPolicy = request.referrerPolicy;
    serialized.reloadNavigation = request.reloadNavigation;
    serialized.historyNavigation = request.historyNavigation;
    return serialized;
  };

  cacheSupport.serializeResponse = (record, body) => {
    const response = record.response;
    const serialized = ObjectCreate(null);
    serialized.type = response.type;
    serialized.status = response.status;
    serialized.statusText = response.statusText;
    serialized.headers = hooks.headerList(record.headers);
    serialized.urlList = copyList(response.urlList);
    serialized.requestIncludesCredentials = response.requestIncludesCredentials;
    serialized.crossOriginResourcePolicy = response.crossOriginResourcePolicy;
    serialized.body = body;
    serialized.internal = response.internal;
    serialized.internalHeaders = response.internalHeaders;
    return serialized;
  };

  // A new Request object of the realm for a serialized request (https://fetch.spec.whatwg.org/#request-create)
  cacheSupport.createRequestObject = (serialized) => {
    const request = createRequest(serialized.url);
    request.method = serialized.method;
    request.mode = serialized.mode;
    request.credentials = serialized.credentials;
    request.cache = serialized.cache;
    request.redirect = serialized.redirect;
    request.integrity = serialized.integrity;
    request.referrer = serialized.referrer;
    request.referrerPolicy = serialized.referrerPolicy;
    request.reloadNavigation = serialized.reloadNavigation === true;
    request.historyNavigation = serialized.historyNavigation === true;
    const headers = hooks.createHeaders(serialized.headers, request.mode === 'no-cors' ? 'request-no-cors' : 'request');
    return createRequestObject(realm, request, headers, apply(abortSignalAny, AbortSignal_, [[]]));
  };

  // A new Response object of the realm for a serialized response (https://fetch.spec.whatwg.org/#response-create)
  cacheSupport.createResponseObject = (serialized) => {
    const response = createResponse();
    response.type = serialized.type;
    response.status = serialized.status;
    response.statusText = serialized.statusText;
    response.urlList = copyList(serialized.urlList);
    response.requestIncludesCredentials = serialized.requestIncludesCredentials;
    response.crossOriginResourcePolicy = serialized.crossOriginResourcePolicy;
    response.body = serialized.body === null ? null : bodyFromBytes(serialized.body);
    response.internal = serialized.internal === undefined ? null : serialized.internal;
    return createResponseObject(realm, response, hooks.createHeaders(serialized.headers, 'immutable'));
  };

  // Reads the body of a request or a response (the body is disturbed): calls onBytes with the bytes, or null without body
  cacheSupport.readBody = (record, onBytes, onError) => {
    // The body of the internal response of an opaque response is read once it is fully received
    const internalBody = record.response.internalBody;
    if (internalBody !== null && internalBody !== undefined) {
      if (!internalBody.done) {
        append(internalBody.waiters, () => cacheSupport.readBody(record, onBytes, onError));
        internalBody.resume();
        return;
      }

      if (internalBody.error !== null) {
        hooks.queueTask(() => onError(internalBody.error));
        return;
      }
    }

    if (record.body === null) {
      onBytes(null);
      return;
    }

    readBytes(record.body, (bytes) => onBytes(bytes), onError, undefined);
  };

  cacheSupport.fetch = (requestObject) => apply(fetch, undefined, [requestObject]);

  // The Request object of a fetch event (https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch): a request
  // of a client, whose headers are immutable and whose signal is the signal of the fetch event
  cacheSupport.createFetchEventRequest = (serialized, signal) => {
    const request = createRequest(serialized.urlList[0]);
    request.urlList = copyList(serialized.urlList);
    request.method = serialized.method;
    request.mode = serialized.mode;
    request.credentials = serialized.credentials;
    request.cache = serialized.cache;
    request.redirect = serialized.redirect;
    request.integrity = serialized.integrity;
    request.referrer = serialized.referrer;
    request.referrerPolicy = serialized.referrerPolicy;
    request.destination = serialized.destination;
    request.keepalive = serialized.keepalive;
    request.targetAddressSpace = serialized.targetAddressSpace;
    request.reloadNavigation = serialized.reloadNavigation;
    request.historyNavigation = serialized.historyNavigation;
    request.origin = serialized.origin;
    request.fetchEvent = serialized.fetchEvent;
    request.body = serialized.body === null ? null : bodyFromBytes(serialized.body);
    return createRequestObject(realm, request, hooks.createHeaders(serialized.headers, 'immutable'), signal);
  };

  // https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch: the body of the Request object of a fetch event that
  // was not responded to, whose body was a stream, is canceled (a later clone() throws). Returns false when the body is
  // unusable (the service worker read it): the request cannot fall back to the network.
  cacheSupport.cancelFetchEventRequestBody = (requestObject) => {
    const record = getRecord(requestObject, 'Request');
    if (record === undefined || record.body === null) return true;
    if (cacheSupport.isDisturbedOrLocked(record)) return false;
    streams.cancel(getBodyStream(record.body), undefined);
    return true;
  };

  // The response of the value given to respondWith() (https://w3c.github.io/ServiceWorker/#dom-fetchevent-respondwith): the
  // body of a Response object is read (the bodies are not streamed to the client); null for another value, or a Response
  // object whose body is disturbed or locked or cannot be read
  cacheSupport.readFetchEventResponse = (value, onResponse) => {
    const record = getRecord(value, 'Response');
    if (record === undefined || cacheSupport.isDisturbedOrLocked(record)) {
      onResponse(null);
      return;
    }

    cacheSupport.readBody(record, (bytes) => onResponse(cacheSupport.serializeResponse(record, bytes)), () => onResponse(null));
  };

  // The response of the value given to respondWith() for a client that reads the body as it arrives: onResponse is called
  // at once with the response, then the chunks of its body are given to onChunk as they are read, until onEnd or onError.
  // Returns the functions that cancel the reading (the client stops reading the body) and that resume it (after onChunk
  // returned false), or null. The body of an opaque
  // response, which the client does not read, is read before the response is given.
  cacheSupport.readFetchEventResponseStreamed = (value, onResponse, onChunk, onEnd, onError) => {
    const record = getRecord(value, 'Response');
    if (record === undefined || cacheSupport.isDisturbedOrLocked(record) || record.body === null || record.response.type === 'opaque' || record.response.type === 'opaqueredirect') {
      cacheSupport.readFetchEventResponse(value, onResponse);
      return null;
    }

    const serialized = cacheSupport.serializeResponse(record, null);
    serialized.streamed = true;
    onResponse(serialized);
    return streams.readChunks(getBodyStream(record.body), onChunk, onEnd, onError);
  };

  const realm = {
    Request,
    Response,
    hooks,
    newPromise,
    promiseRejectedWith,
    toArrayBuffer,
    toUint8Array: (bytes, isOwned) => new Uint8Array_(toArrayBuffer(bytes, isOwned)),
  };
  // Response.prototype.arrayBuffer() for WebAssembly.compileStreaming(), before the page can replace it
  cacheSupport.responseArrayBuffer = Response.prototype.arrayBuffer;
  return { Request, Response, fetch, fetchLater, FetchLaterResult, cacheSupport };
});
