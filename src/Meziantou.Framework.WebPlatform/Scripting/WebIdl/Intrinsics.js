// The intrinsics used by the scripts of the implementation (Fetch.js, Streams.js, CacheStorage.js, WebCrypto.js and
// Observable.js), read when the realm is created, before any script of the page runs. These scripts are evaluated in the
// realm of the page when one of their interfaces is first used: they read the intrinsics from this object (given as
// hooks.intrinsics), not from the global object, which the page can patch before (e.g. WeakMap.prototype.set, which would
// receive the internal slots of the objects, or Reflect.apply). The other scripts of the implementation (the structured
// clone algorithm, the iterators of the interfaces, WebAssembly...) and the C# code of the realm (WebIdlRealm.GetIntrinsic:
// the promises of the platform, Object.freeze...) use them too, with the helper functions at the end.
//
// The built-in objects are shared with the page, which can also change the ones that the language uses without naming them.
// The rules of these scripts, so that they neither run the code of the page nor give it their internal objects, except where
// the specifications say so:
// - Their objects have no prototype ({ __proto__: null }, ObjectCreate(null)): a missing member, the get and set members of a
//   property descriptor and the assignment of a new member would reach the accessors that the page adds to Object.prototype.
//   Their lists are created with createList(), or changed with append() when they need the prototype of the arrays.
// - The values given to the page are ordinary: their members are defined (literals, createDataProperty()), not assigned.
// - An array is read by index: the for-of statements, the spreads and the array patterns call Array.prototype[@@iterator].
// - The methods are called with apply() or uncurryThis(), not as members of a string, an array, a Set...
// - RegExpExec is used rather than RegExp.prototype.test, which calls the exec method of the page, and a buffer is copied
//   rather than sliced: ArrayBuffer.prototype.slice reads the species constructor.
// - A promise is not resolved with an internal object, whose then member is read, unless the object has no prototype. It is
//   resolved with adopt(promise) rather than with a promise of the script, whose then method is the one of the page.
//
// performPromiseThen is the function of IJsAdapter.GetPerformPromiseThen, or undefined.
((performPromiseThen) => {
  'use strict';

  const getOwnPropertyDescriptor = Object.getOwnPropertyDescriptor;
  const getPrototypeOf = Object.getPrototypeOf;
  const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;
  const arrayPrototype = Array.prototype;
  const typedArrayPrototype = getPrototypeOf(Uint8Array.prototype);
  const apply = Reflect.apply;
  const functionBind = Function.prototype.bind;
  const functionCall = Function.prototype.call;
  const PromiseConstructor = Promise;
  const promiseResolve = Promise.resolve;
  const promiseReject = Promise.reject;
  // PerformPromiseThen (https://tc39.es/ecma262/#sec-performpromisethen): Promise.prototype.then also reads the constructor
  // property of the promise, an accessor of the page would receive the promises of the implementation
  const promiseThen = performPromiseThen ?? Promise.prototype.then;
  const errorStack = getOwnPropertyDescriptor(Error.prototype, 'stack');
  const noop = () => {};
  const defineProperty = Object.defineProperty;
  const SymbolIterator = Symbol.iterator;
  const arrayBufferDetached = getter(ArrayBuffer.prototype, 'detached');
  const typedArrayBuffer = getter(typedArrayPrototype, 'buffer');
  const dataViewBuffer = getter(DataView.prototype, 'buffer');
  const ownKeys = Reflect.ownKeys;
  const setPrototypeOf = Reflect.setPrototypeOf;
  const SymbolToStringTag = Symbol.toStringTag;
  const stringSlice = String.prototype.slice;
  const stringIndexOf = String.prototype.indexOf;
  const isBufferDetached = (buffer) => { try { return apply(arrayBufferDetached, buffer, []); } catch { return false; } };

  // The typed array constructors of the realm (Float16Array may not exist)
  const typedArrayConstructors = { __proto__: null };
  const typedArrayNames = ['Int8Array', 'Uint8Array', 'Uint8ClampedArray', 'Int16Array', 'Uint16Array', 'Int32Array', 'Uint32Array', 'Float16Array', 'Float32Array', 'Float64Array', 'BigInt64Array', 'BigUint64Array'];
  for (let i = 0; i < typedArrayNames.length; i++) {
    const name = typedArrayNames[i];
    if (typeof globalThis[name] === 'function') typedArrayConstructors[name] = globalThis[name];
  }

  // The getters of the [[OriginalFlags]] of a regular expression (RegExp.prototype.flags reads the properties of the object)
  const regExpFlagNames = { __proto__: null, hasIndices: 'd', global: 'g', ignoreCase: 'i', multiline: 'm', dotAll: 's', unicode: 'u', unicodeSets: 'v', sticky: 'y' };
  const regExpFlagGetters = [];
  for (const name in regExpFlagNames) {
    if (name in RegExp.prototype) regExpFlagGetters.push({ __proto__: null, flag: regExpFlagNames[name], getter: getter(RegExp.prototype, name) });
  }

  const createDataProperty = (object, key, value) => {
    defineProperty(object, key, { __proto__: null, value, writable: true, enumerable: true, configurable: true });
  };
  const createList = () => {
    const list = [];
    setPrototypeOf(list, null);
    return list;
  };

  const uncurryThis = (f) => apply(functionBind, functionCall, [f]);
  const callPromiseThen = uncurryThis(promiseThen);
  const adoptedPromisePrototype = {
    __proto__: null,
    then(onFulfilled, onRejected) { callPromiseThen(this.promise, onFulfilled, onRejected); },
  };

  const setForEach = Set.prototype.forEach;

  return Object.freeze({
    __proto__: null,

    // Objects
    apply,
    ownKeys,
    ReflectSet: Reflect.set,
    ReflectConstruct: Reflect.construct,
    ReflectGet: Reflect.get,
    ReflectHas: Reflect.has,
    ReflectGetOwnPropertyDescriptor: Reflect.getOwnPropertyDescriptor,
    ReflectDefineProperty: Reflect.defineProperty,
    ReflectDeleteProperty: Reflect.deleteProperty,
    ReflectGetPrototypeOf: Reflect.getPrototypeOf,
    ReflectSetPrototypeOf: setPrototypeOf,
    Proxy_: Proxy,
    ObjectPreventExtensions: Object.preventExtensions,
    Object_: Object,
    ObjectKeys: Object.keys,
    hasOwn: Object.prototype.hasOwnProperty,
    objectToString: Object.prototype.toString,
    ObjectCreate: Object.create,
    ObjectFreeze: Object.freeze,
    ObjectPrototype: Object.prototype,
    defineProperty,
    getOwnPropertyDescriptor,
    getPrototypeOf,

    // Numbers, dates and errors
    Boolean_: Boolean,
    Number_: Number,
    String_: String,
    Date_: Date,
    RegExp_: RegExp,
    booleanValueOf: Boolean.prototype.valueOf,
    numberValueOf: Number.prototype.valueOf,
    stringValueOf: String.prototype.valueOf,
    bigIntValueOf: BigInt.prototype.valueOf,
    symbolValueOf: Symbol.prototype.valueOf,
    dateGetTime: Date.prototype.getTime,
    regExpSource: getter(RegExp.prototype, 'source'),
    regExpFlagGetters: regExpFlagGetters,
    parseInt,
    parseFloat,
    MathMin: Math.min,
    MathMax: Math.max,
    MathTrunc: Math.trunc,
    MathFloor: Math.floor,
    MathCeil: Math.ceil,
    NumberIsInteger: Number.isInteger,
    NumberIsNaN: Number.isNaN,
    NumberParseInt: Number.parseInt,
    BigInt_: BigInt,
    DateNow: Date.now,
    Error_: Error,
    TypeError_: TypeError,
    RangeError_: RangeError,
    EvalError_: EvalError,
    ReferenceError_: ReferenceError,
    SyntaxError_: SyntaxError,
    URIError_: URIError,
    errorStackGetter: errorStack !== undefined && typeof errorStack.get === 'function' ? errorStack.get : null,

    // Promises and collections
    Promise_: PromiseConstructor,
    promiseThen,
    promiseReject,
    promiseWithResolvers: Promise.withResolvers,
    WeakRef_: WeakRef,
    weakRefDeref: WeakRef.prototype.deref,
    WeakMap_: WeakMap,
    weakMapGet: WeakMap.prototype.get,
    weakMapSet: WeakMap.prototype.set,
    weakMapHas: WeakMap.prototype.has,
    weakSetHas: WeakSet.prototype.has,
    Map_: Map,
    mapGet: Map.prototype.get,
    mapSet: Map.prototype.set,
    mapHas: Map.prototype.has,
    mapEntries: Map.prototype.entries,
    mapSize: getter(Map.prototype, 'size'),
    mapIteratorNext: getPrototypeOf(new Map().entries()).next,
    Set_: Set,
    setAdd: Set.prototype.add,
    setDelete: Set.prototype.delete,
    setHas: Set.prototype.has,
    setClear: Set.prototype.clear,
    setValues: Set.prototype.values,
    setSize: getter(Set.prototype, 'size'),
    setIteratorNext: getPrototypeOf(new Set().values()).next,
    Array_: Array,
    ArrayIsArray: Array.isArray,
    arrayPush: Array.prototype.push,
    arrayIncludes: Array.prototype.includes,
    arraySlice: Array.prototype.slice,
    arrayIndexOf: Array.prototype.indexOf,
    arraySplice: Array.prototype.splice,
    arrayEntries: arrayPrototype.entries,
    arrayKeys: arrayPrototype.keys,
    arrayValues: arrayPrototype.values,
    arrayForEach: arrayPrototype.forEach,
    IteratorPrototype: getPrototypeOf(getPrototypeOf(arrayPrototype[Symbol.iterator]())),
    AsyncIteratorPrototype: getPrototypeOf(getPrototypeOf(async function* () {}).prototype),
    Function_: Function,
    ErrorPrototype: Error.prototype,

    // Symbols
    SymbolAsyncIterator: Symbol.asyncIterator,
    SymbolIterator,
    SymbolToStringTag,
    SymbolHasInstance: Symbol.hasInstance,
    SymbolIsConcatSpreadable: Symbol.isConcatSpreadable,
    SymbolToPrimitive: Symbol.toPrimitive,

    // Buffers
    ArrayBuffer_: ArrayBuffer,
    ArrayBufferIsView: ArrayBuffer.isView,
    arrayBufferSlice: ArrayBuffer.prototype.slice,
    arrayBufferTransfer: ArrayBuffer.prototype.transfer,
    arrayBufferByteLength: getter(ArrayBuffer.prototype, 'byteLength'),
    arrayBufferDetached,
    arrayBufferMaxByteLength: getter(ArrayBuffer.prototype, 'maxByteLength'),
    arrayBufferResize: ArrayBuffer.prototype.resize,
    arrayBufferResizable: getter(ArrayBuffer.prototype, 'resizable'),
    Uint8Array_: Uint8Array,
    typedArrayConstructors: Object.freeze(typedArrayConstructors),
    typedArrayPrototype,
    typedArrayName: getter(typedArrayPrototype, Symbol.toStringTag),
    typedArrayBuffer,
    typedArrayByteOffset: getter(typedArrayPrototype, 'byteOffset'),
    typedArrayByteLength: getter(typedArrayPrototype, 'byteLength'),
    typedArrayLength: getter(typedArrayPrototype, 'length'),
    typedArraySet: typedArrayPrototype.set,
    typedArrayKeys: typedArrayPrototype.keys,
    typedArraySlice: typedArrayPrototype.slice,
    DataView_: DataView,
    dataViewBuffer,
    dataViewByteOffset: getter(DataView.prototype, 'byteOffset'),
    dataViewByteLength: getter(DataView.prototype, 'byteLength'),

    // Strings and JSON
    JSONParse: JSON.parse,
    JSONStringify: JSON.stringify,
    StringFromCharCode: String.fromCharCode,
    stringCharCodeAt: String.prototype.charCodeAt,
    stringTrim: String.prototype.trim,
    stringSlice,
    stringIndexOf,
    stringToLowerCase: String.prototype.toLowerCase,
    stringToUpperCase: String.prototype.toUpperCase,
    stringStartsWith: String.prototype.startsWith,
    stringEndsWith: String.prototype.endsWith,
    stringLastIndexOf: String.prototype.lastIndexOf,
    stringToWellFormed: String.prototype.toWellFormed,
    RegExpExec: RegExp.prototype.exec,

    // Returns a function that calls f with its first argument as this value: uncurryThis(arrayPush)(list, item) is
    // apply(arrayPush, list, [item]) without the array of the arguments, for the code that runs for each value
    uncurryThis,
    functionCall,
    // OrdinaryHasInstance (https://tc39.es/ecma262/#sec-ordinaryhasinstance): instanceof calls the @@hasInstance method of the page
    functionHasInstance: Function.prototype[Symbol.hasInstance],

    // CreateDataProperty (https://tc39.es/ecma262/#sec-createdataproperty): unlike an assignment, it does not run a setter of
    // the prototype
    createDataProperty,
    // Appends a value to an array that has the prototype of the arrays (an array given to the page or to its functions)
    append: (list, value) => createDataProperty(list, list.length, value),
    // A list of a script: an array without prototype, whose elements can be assigned (list[list.length] = item)
    createList,
    // A copy of an array, as a list
    copyList: (list) => {
      const result = createList();
      for (let i = 0; i < list.length; i++) result[i] = list[i];
      return result;
    },
    // A value that resolves a promise with a promise of the script (or with another value), in as many microtasks as the promise
    // itself: the callback of a reaction can return it
    adopt: (promise) => (typeof promise !== 'object' || promise === null ? promise : { __proto__: adoptedPromisePrototype, promise }),
    // The parts of a string between the occurrences of a separator, as a list
    splitString: (string, separator) => {
      const result = createList();
      let start = 0;
      for (let end; (end = apply(stringIndexOf, string, [separator, start])) >= 0; start = end + separator.length) {
        result[result.length] = apply(stringSlice, string, [start, end]);
      }

      result[result.length] = apply(stringSlice, string, [start]);
      return result;
    },
    // The values of a set, as a list
    setToList: (set) => {
      const result = createList();
      apply(setForEach, set, [(value) => { result[result.length] = value; }]);
      return result;
    },
    // The descriptor of an own property, without prototype: it can be given to defineProperty
    getOwnProperty: (object, key) => {
      const descriptor = getOwnPropertyDescriptor(object, key);
      if (descriptor !== undefined) setPrototypeOf(descriptor, null);
      return descriptor;
    },
    // Makes the members of a class follow WebIDL: the operations and the attributes are enumerable, and the class has a
    // @@toStringTag. The members of lengths are the lengths of the functions that have optional arguments: the constructor,
    // a static operation (@name) or an operation.
    defineInterface: (constructor, name, lengths = { __proto__: null }) => {
      const prototype = constructor.prototype;
      const memberKeys = ownKeys(prototype);
      for (let i = 0; i < memberKeys.length; i++) {
        const key = memberKeys[i];
        if (key !== 'constructor') defineProperty(prototype, key, { __proto__: null, enumerable: typeof key === 'string' });
      }

      const staticKeys = ownKeys(constructor);
      for (let i = 0; i < staticKeys.length; i++) {
        const key = staticKeys[i];
        if (key !== 'length' && key !== 'name' && key !== 'prototype') defineProperty(constructor, key, { __proto__: null, enumerable: true });
      }

      const lengthKeys = ownKeys(lengths);
      for (let i = 0; i < lengthKeys.length; i++) {
        const key = lengthKeys[i];
        const target = key === 'constructor' ? constructor : key[0] === '@' ? constructor[apply(stringSlice, key, [1])] : prototype[key];
        defineProperty(target, 'length', { __proto__: null, value: lengths[key], writable: false, enumerable: false, configurable: true });
      }

      defineProperty(prototype, SymbolToStringTag, { __proto__: null, value: name, writable: false, enumerable: false, configurable: true });
    },

    // The steps of the platform that need a script (WebIdlRealm): their functions use the intrinsics above, so that the
    // resolving functions of the promises of the platform and the values of the platform are not given to the page
    // https://webidl.spec.whatwg.org/#a-new-promise
    createPromiseCapability: () => {
      let resolve, reject;
      const promise = new PromiseConstructor((a, b) => { resolve = a; reject = b; });
      return [promise, resolve, reject];
    },
    // https://webidl.spec.whatwg.org/#a-promise-resolved-with
    resolvePromise: (value) => apply(promiseResolve, PromiseConstructor, [value]),
    // https://webidl.spec.whatwg.org/#a-promise-rejected-with
    rejectPromise: (reason) => apply(promiseReject, PromiseConstructor, [reason]),
    // https://webidl.spec.whatwg.org/#mark-a-promise-as-handled: a reaction that does nothing handles the rejection
    markAsHandled: (promise) => { apply(promiseThen, promise, [undefined, noop]); },
    // Adds the reactions to a promise: false when the value is not a promise (Promise.prototype.then throws a TypeError)
    observePromise: (value, onFulfilled, onRejected) => {
      try { apply(promiseThen, value, [onFulfilled, onRejected]); return true; } catch { return false; }
    },
    // https://webidl.spec.whatwg.org/#wait-for-all: the values are resolved (or rejected when rejected[i] is true)
    waitForAll: (values, rejected, success, failure) => {
      const total = values.length;
      if (total === 0) {
        apply(promiseThen, apply(promiseResolve, PromiseConstructor, []), [() => success()]);
        return;
      }

      let fulfilledCount = 0;
      let isRejected = false;
      const onFulfilled = () => {
        fulfilledCount++;
        if (fulfilledCount === total) success();
      };
      const onRejected = (reason) => {
        if (isRejected) return;
        isRejected = true;
        failure(reason);
      };
      for (let i = 0; i < total; i++) {
        const promise = apply(rejected[i] ? promiseReject : promiseResolve, PromiseConstructor, [values[i]]);
        apply(promiseThen, promise, [onFulfilled, onRejected]);
      }
    },
    // The values of an iterable whose @@iterator method was read (e.g. the results of a WebAssembly host function)
    iterableToList: (iterable, method) => {
      const result = [];
      for (const value of { [SymbolIterator]() { return apply(method, iterable, []); } }) createDataProperty(result, result.length, value);
      return result;
    },
    // Whether the buffer of a buffer source is detached (false when the value is not a buffer source)
    isDetached: (value) => {
      try { return isBufferDetached(apply(typedArrayBuffer, value, [])); } catch { }
      try { return isBufferDetached(apply(dataViewBuffer, value, [])); } catch { }
      return isBufferDetached(value);
    },
  });
})
