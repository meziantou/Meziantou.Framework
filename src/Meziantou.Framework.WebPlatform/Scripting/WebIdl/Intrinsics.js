// The intrinsics used by the scripts of the implementation (Fetch.js, Streams.js, CacheStorage.js, WebCrypto.js and
// Observable.js), read when the realm is created, before any script of the page runs. These scripts are evaluated in the
// realm of the page when one of their interfaces is first used: they read the intrinsics from this object (given as
// hooks.intrinsics), not from the global object, which the page can patch before (e.g. WeakMap.prototype.set, which would
// receive the internal slots of the objects, or Reflect.apply).
(() => {
  'use strict';

  const getOwnPropertyDescriptor = Object.getOwnPropertyDescriptor;
  const getPrototypeOf = Object.getPrototypeOf;
  const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
  const typedArrayPrototype = getPrototypeOf(Uint8Array.prototype);

  // The typed array constructors of the realm (Float16Array may not exist)
  const typedArrayConstructors = { __proto__: null };
  const typedArrayNames = ['Int8Array', 'Uint8Array', 'Uint8ClampedArray', 'Int16Array', 'Uint16Array', 'Int32Array', 'Uint32Array', 'Float16Array', 'Float32Array', 'Float64Array', 'BigInt64Array', 'BigUint64Array'];
  for (let i = 0; i < typedArrayNames.length; i++) {
    const name = typedArrayNames[i];
    if (typeof globalThis[name] === 'function') typedArrayConstructors[name] = globalThis[name];
  }

  return Object.freeze({
    __proto__: null,

    // Objects
    apply: Reflect.apply,
    ownKeys: Reflect.ownKeys,
    ObjectCreate: Object.create,
    ObjectFreeze: Object.freeze,
    ObjectPrototype: Object.prototype,
    defineProperty: Object.defineProperty,
    getOwnPropertyDescriptor,
    getPrototypeOf,

    // Numbers, dates and errors
    MathMin: Math.min,
    MathMax: Math.max,
    MathTrunc: Math.trunc,
    MathFloor: Math.floor,
    NumberIsInteger: Number.isInteger,
    NumberIsNaN: Number.isNaN,
    NumberParseInt: Number.parseInt,
    BigInt_: BigInt,
    DateNow: Date.now,
    Error_: Error,
    TypeError_: TypeError,
    RangeError_: RangeError,

    // Promises and collections
    Promise_: Promise,
    promiseThen: Promise.prototype.then,
    promiseReject: Promise.reject,
    WeakMap_: WeakMap,
    weakMapGet: WeakMap.prototype.get,
    weakMapSet: WeakMap.prototype.set,
    Set_: Set,
    Array_: Array,
    ArrayIsArray: Array.isArray,
    arrayPush: Array.prototype.push,
    arrayIncludes: Array.prototype.includes,
    arraySlice: Array.prototype.slice,
    arrayIndexOf: Array.prototype.indexOf,
    arraySplice: Array.prototype.splice,

    // Symbols
    SymbolAsyncIterator: Symbol.asyncIterator,
    SymbolIterator: Symbol.iterator,
    SymbolToStringTag: Symbol.toStringTag,

    // Buffers
    ArrayBuffer_: ArrayBuffer,
    arrayBufferSlice: ArrayBuffer.prototype.slice,
    arrayBufferTransfer: ArrayBuffer.prototype.transfer,
    arrayBufferByteLength: getter(ArrayBuffer.prototype, 'byteLength'),
    arrayBufferDetached: getter(ArrayBuffer.prototype, 'detached'),
    arrayBufferResizable: getter(ArrayBuffer.prototype, 'resizable'),
    Uint8Array_: Uint8Array,
    typedArrayConstructors: Object.freeze(typedArrayConstructors),
    typedArrayPrototype,
    typedArrayName: getter(typedArrayPrototype, Symbol.toStringTag),
    typedArrayBuffer: getter(typedArrayPrototype, 'buffer'),
    typedArrayByteOffset: getter(typedArrayPrototype, 'byteOffset'),
    typedArrayByteLength: getter(typedArrayPrototype, 'byteLength'),
    typedArrayLength: getter(typedArrayPrototype, 'length'),
    typedArraySet: typedArrayPrototype.set,
    typedArraySlice: typedArrayPrototype.slice,
    DataView_: DataView,
    dataViewBuffer: getter(DataView.prototype, 'buffer'),
    dataViewByteOffset: getter(DataView.prototype, 'byteOffset'),
    dataViewByteLength: getter(DataView.prototype, 'byteLength'),

    // Strings and JSON
    JSONParse: JSON.parse,
    JSONStringify: JSON.stringify,
    StringFromCharCode: String.fromCharCode,
    stringCharCodeAt: String.prototype.charCodeAt,
    stringSplit: String.prototype.split,
    stringTrim: String.prototype.trim,
    stringSlice: String.prototype.slice,
    stringStartsWith: String.prototype.startsWith,
    stringEndsWith: String.prototype.endsWith,
    stringLastIndexOf: String.prototype.lastIndexOf,
    RegExpTest: RegExp.prototype.test,
  });
})()
