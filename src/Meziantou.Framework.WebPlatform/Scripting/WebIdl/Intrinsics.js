// The intrinsics used by the scripts of the bindings (Fetch.js, Streams.js, WebCrypto.js, Observable.js and
// CacheStorage.js), captured when the realm is created, before any script of the page runs.
//
// The scripts of the bindings run in the realm of the page and are evaluated when one of their interfaces is first used:
// the page may have replaced the properties of the global object and of the built-in objects by then (e.g. Reflect.apply
// or WeakMap.prototype.set), and a replaced function would receive the internal records of the bindings. The scripts read
// these intrinsics instead of the properties of the global object.
//
// The keys are the paths of the properties; "get " prefixes the getter of an accessor property.
(function () {
  'use strict';

  const getOwnPropertyDescriptor = Object.getOwnPropertyDescriptor;
  const getPrototypeOf = Object.getPrototypeOf;
  const getter = (o, k) => {
    const descriptor = getOwnPropertyDescriptor(o, k);
    return descriptor === undefined ? undefined : descriptor.get;
  };
  const typedArrayPrototype = getPrototypeOf(Uint8Array.prototype);
  const globalObject = globalThis;
  const optional = (name) => (typeof globalObject[name] === 'function' ? globalObject[name] : undefined);

  return Object.freeze({
    __proto__: null,
    globalThis: globalObject,

    'Reflect.apply': Reflect.apply,
    'Reflect.ownKeys': Reflect.ownKeys,
    'Object.create': Object.create,
    'Object.defineProperty': Object.defineProperty,
    'Object.getOwnPropertyDescriptor': getOwnPropertyDescriptor,
    'Object.getPrototypeOf': getPrototypeOf,
    'Object.freeze': Object.freeze,
    'Object.prototype': Object.prototype,
    'Math.floor': Math.floor,
    'Math.min': Math.min,
    'Math.trunc': Math.trunc,
    'Number.isInteger': Number.isInteger,
    'Number.isNaN': Number.isNaN,
    'Number.parseInt': Number.parseInt,
    'JSON.parse': JSON.parse,
    'JSON.stringify': JSON.stringify,
    'String.fromCharCode': String.fromCharCode,
    'String.prototype.charCodeAt': String.prototype.charCodeAt,
    'String.prototype.split': String.prototype.split,
    'String.prototype.trim': String.prototype.trim,
    'String.prototype.slice': String.prototype.slice,
    'String.prototype.startsWith': String.prototype.startsWith,
    'String.prototype.endsWith': String.prototype.endsWith,
    'String.prototype.lastIndexOf': String.prototype.lastIndexOf,
    'RegExp.prototype.test': RegExp.prototype.test,
    'Symbol.asyncIterator': Symbol.asyncIterator,
    'Symbol.iterator': Symbol.iterator,
    'Symbol.toStringTag': Symbol.toStringTag,

    Error,
    TypeError,
    RangeError,
    BigInt,
    Array,
    'Array.prototype.push': Array.prototype.push,
    'Array.prototype.includes': Array.prototype.includes,
    'Array.prototype.indexOf': Array.prototype.indexOf,
    'Array.prototype.slice': Array.prototype.slice,
    'Array.prototype.splice': Array.prototype.splice,
    Promise,
    'Promise.prototype.then': Promise.prototype.then,
    'Promise.reject': Promise.reject,
    WeakMap,
    'WeakMap.prototype.get': WeakMap.prototype.get,
    'WeakMap.prototype.set': WeakMap.prototype.set,

    ArrayBuffer,
    'ArrayBuffer.prototype.slice': ArrayBuffer.prototype.slice,
    'ArrayBuffer.prototype.transfer': ArrayBuffer.prototype.transfer,
    'get ArrayBuffer.prototype.byteLength': getter(ArrayBuffer.prototype, 'byteLength'),
    'get ArrayBuffer.prototype.detached': getter(ArrayBuffer.prototype, 'detached'),
    'get ArrayBuffer.prototype.resizable': getter(ArrayBuffer.prototype, 'resizable'),
    // The global object has no SharedArrayBuffer property when the agent cluster is not cross-origin isolated: it is
    // removed after the creation of the realm
    'get SharedArrayBuffer.prototype.byteLength': typeof SharedArrayBuffer === 'function' ? getter(SharedArrayBuffer.prototype, 'byteLength') : undefined,
    DataView,
    'get DataView.prototype.buffer': getter(DataView.prototype, 'buffer'),
    'get DataView.prototype.byteOffset': getter(DataView.prototype, 'byteOffset'),
    'get DataView.prototype.byteLength': getter(DataView.prototype, 'byteLength'),
    '%TypedArray%.prototype': typedArrayPrototype,
    '%TypedArray%.prototype.set': typedArrayPrototype.set,
    '%TypedArray%.prototype.slice': typedArrayPrototype.slice,
    'get %TypedArray%.prototype[@@toStringTag]': getter(typedArrayPrototype, Symbol.toStringTag),
    'get %TypedArray%.prototype.buffer': getter(typedArrayPrototype, 'buffer'),
    'get %TypedArray%.prototype.byteOffset': getter(typedArrayPrototype, 'byteOffset'),
    'get %TypedArray%.prototype.byteLength': getter(typedArrayPrototype, 'byteLength'),
    'get %TypedArray%.prototype.length': getter(typedArrayPrototype, 'length'),
    Int8Array,
    Uint8Array,
    Uint8ClampedArray,
    Int16Array,
    Uint16Array,
    Int32Array,
    Uint32Array,
    Float16Array: optional('Float16Array'),
    Float32Array,
    Float64Array,
    BigInt64Array,
    BigUint64Array,
  });
})
