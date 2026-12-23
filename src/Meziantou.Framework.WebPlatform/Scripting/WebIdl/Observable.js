// The Observable API (https://wicg.github.io/observable/): the Observable and Subscriber interfaces, and the steps of
// EventTarget.prototype.when(). It is implemented in JavaScript because its algorithms are made of callbacks, promises,
// iterators and abort signals, whose microtask timing is the one of the engine.
//
// The script is evaluated once per realm, when one of its members is first used. It is a function called with the hooks
// of the host, and returns the interface objects and when(). The internal slots of the objects are stored in records
// (objects without prototype) associated with the objects by a WeakMap shared by the realms of the agent, so that an
// Observable of an iframe is an Observable for the operators of the parent document.
(function (hooks) {
  'use strict';

  // ------------------------------------------------------------------------------------------------------------------
  // Intrinsics
  // ------------------------------------------------------------------------------------------------------------------

  // The intrinsics of the realm, read when the realm was created (Intrinsics.js): the page may have patched the global
  // object before this script is evaluated
  const {
    apply, ownKeys, ObjectCreate, defineProperty, getOwnPropertyDescriptor, MathTrunc, TypeError_, RangeError_, Promise_, promiseThen,
    promiseReject: promiseRejectFunction, weakMapGet, weakMapSet, arrayPush, arraySlice, arrayIndexOf, arraySplice, SymbolAsyncIterator,
    SymbolIterator, SymbolToStringTag, Error_, stringSplit, stringTrim, stringSlice, stringStartsWith, stringEndsWith, stringLastIndexOf,
    NumberParseInt, uncurryThis, functionCall,
  } = hooks.intrinsics;
  const getter = (o, k) => getOwnPropertyDescriptor(o, k).get;

  const { AbortController: AbortController_, AbortSignal: AbortSignal_ } = hooks.interfaces;
  // The original members of the interfaces (not the properties of the prototypes, which the page can replace)
  const {
    'AbortController.signal': abortControllerSignal, 'AbortController.abort': abortControllerAbort, 'AbortSignal.aborted': abortSignalAborted,
    'AbortSignal.reason': abortSignalReason, 'AbortSignal.any': abortSignalAny, 'EventTarget.addEventListener': addEventListener,
  } = hooks.members;
  const addAbortAlgorithm = hooks.addAbortAlgorithm;
  const hostReportException = hooks.reportException;
  const isFullyActive = hooks.isFullyActive;
  const hostIsPromise = hooks.isPromise;

  // https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception: the host locates an error object where it
  // was created, and another value at the first frame of the stack that is in a script (this script has no URL)
  function reportException(value) {
    hostReportException(value, callerLocation());
  }

  // Parses the frames of the stack ("at name (url:line:column)" or "at url:line:column"): [url, line, column] or undefined
  function callerLocation() {
    const stack = new Error_().stack;
    if (typeof stack !== 'string') return undefined;
    const lines = apply(stringSplit, stack, ['\n']);
    for (let i = 0; i < lines.length; i++) {
      let frame = apply(stringTrim, lines[i], []);
      if (!apply(stringStartsWith, frame, ['at '])) continue;
      frame = apply(stringSlice, frame, [3]);
      const open = apply(stringLastIndexOf, frame, [' (']);
      if (open >= 0 && apply(stringEndsWith, frame, [')'])) frame = apply(stringSlice, frame, [open + 2, -1]);
      const columnSeparator = apply(stringLastIndexOf, frame, [':']);
      if (columnSeparator <= 0) continue;
      const lineSeparator = apply(stringLastIndexOf, frame, [':', columnSeparator - 1]);
      if (lineSeparator <= 0) continue;
      const url = apply(stringSlice, frame, [0, lineSeparator]);
      const line = NumberParseInt(apply(stringSlice, frame, [lineSeparator + 1, columnSeparator]), 10);
      const column = NumberParseInt(apply(stringSlice, frame, [columnSeparator + 1]), 10);
      if (url === '<anonymous>' || url === '' || !(line > 0)) continue;
      return [url, line, column];
    }

    return undefined;
  }

  // call(f, thisValue, ...args): the callbacks are called for each value, without an array of arguments
  const call = uncurryThis(functionCall);
  const push = uncurryThis(arrayPush);
  const copy = uncurryThis(arraySlice);
  const remove = (list, item) => {
    const index = apply(arrayIndexOf, list, [item]);
    if (index >= 0) apply(arraySplice, list, [index, 1]);
  };

  // ------------------------------------------------------------------------------------------------------------------
  // Internal slots
  // ------------------------------------------------------------------------------------------------------------------

  const internals = hooks.internals;
  const getInternals = uncurryThis(weakMapGet);
  const isObject = (value) => (typeof value === 'object' && value !== null) || typeof value === 'function';

  // Associates an object with its record. Returns the object.
  function setRecord(object, record) {
    apply(weakMapSet, internals, [object, record]);
    return object;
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

  // ------------------------------------------------------------------------------------------------------------------
  // Promises and abort signals
  // ------------------------------------------------------------------------------------------------------------------

  const noop = () => {};

  // A promise with its resolving functions (resolving or rejecting a settled promise does nothing)
  function newPromise() {
    const deferred = ObjectCreate(null);
    deferred.promise = new Promise_((resolve, reject) => {
      deferred.resolve = resolve;
      deferred.reject = reject;
    });
    return deferred;
  }

  // https://webidl.spec.whatwg.org/#a-promise-resolved-with
  const promiseResolvedWith = (value) => new Promise_((resolve) => resolve(value));
  const promiseRejectedWith = (reason) => apply(promiseRejectFunction, Promise_, [reason]);
  const performPromiseThen = (promise, onFulfilled, onRejected) => apply(promiseThen, promise, [onFulfilled, onRejected]);
  const uponPromise = (promise, onFulfilled, onRejected) => { performPromiseThen(performPromiseThen(promise, onFulfilled, onRejected), undefined, noop); };

  // Runs the steps of an operation that returns a promise: the exceptions are converted to rejected promises
  function promiseOperation(steps) {
    try {
      return steps();
    } catch (error) {
      return promiseRejectedWith(error);
    }
  }

  const newAbortController = () => new AbortController_();
  const controllerSignal = uncurryThis(abortControllerSignal);
  const signalAbort = (controller, reason) => { apply(abortControllerAbort, controller, [reason]); };
  const signalAbortWithoutReason = (controller) => { apply(abortControllerAbort, controller, []); };
  const isAborted = uncurryThis(abortSignalAborted);
  const abortReason = uncurryThis(abortSignalReason);

  // https://dom.spec.whatwg.org/#create-a-dependent-abort-signal
  const dependentSignal = (signals) => apply(abortSignalAny, AbortSignal_, [signals]);

  function isAbortSignal(value) {
    if (!isObject(value)) return false;
    try {
      isAborted(value);
      return true;
    } catch {
      return false;
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WebIDL conversions (https://webidl.spec.whatwg.org/#es-type-mapping)
  // ------------------------------------------------------------------------------------------------------------------

  function requireArguments(count, required, operation) {
    if (count < required) throw new TypeError_(`Failed to execute '${operation}': ${required} argument${required > 1 ? 's' : ''} required, but only ${count} present`);
  }

  function convertDictionary(value, context) {
    if (value !== undefined && value !== null && !isObject(value)) throw new TypeError_(`${context} is not an object`);
    return value;
  }

  const getMember = (dictionary, key) => dictionary === undefined || dictionary === null ? undefined : dictionary[key];

  function convertCallback(value, context) {
    if (typeof value !== 'function') throw new TypeError_(`${context} is not a function`);
    return value;
  }

  function convertOptionalCallback(value, context) {
    return value === undefined ? undefined : convertCallback(value, context);
  }

  // unsigned long long (https://webidl.spec.whatwg.org/#es-unsigned-long-long), without [EnforceRange] or [Clamp]
  function convertUnsignedLongLong(value) {
    let x = +value;
    if (x !== x || x === Infinity || x === -Infinity) return 0;
    x = MathTrunc(x) % 18446744073709551616;
    if (x < 0) x += 18446744073709551616;
    return x === 0 ? 0 : x;
  }

  // SubscribeOptions: the signal is undefined when the member is not present
  function convertSubscribeOptions(value) {
    convertDictionary(value, 'options');
    const signal = getMember(value, 'signal');
    if (signal !== undefined && !isAbortSignal(signal)) throw new TypeError_("Failed to read the 'signal' property from 'SubscribeOptions': the value is not an AbortSignal");
    const result = ObjectCreate(null);
    result.signal = signal;
    return result;
  }

  // ObserverUnion: (ObservableSubscriptionCallback or SubscriptionObserver), converted to an internal observer that
  // invokes the callbacks with the "report" exception behavior
  function convertObserverUnion(value) {
    const observer = newInternalObserver();
    if (typeof value === 'function') {
      observer.next = (v) => invokeAndReport(value, v);
      return observer;
    }

    convertDictionary(value, 'observer');
    // The members of a dictionary are read in lexicographical order
    const complete = convertOptionalCallback(getMember(value, 'complete'), "The 'complete' member of the observer");
    const error = convertOptionalCallback(getMember(value, 'error'), "The 'error' member of the observer");
    const next = convertOptionalCallback(getMember(value, 'next'), "The 'next' member of the observer");
    if (next !== undefined) observer.next = (v) => invokeAndReport(next, v);
    if (error !== undefined) observer.error = (e) => invokeAndReport(error, e);
    if (complete !== undefined) observer.complete = () => invokeWithoutArgumentAndReport(complete);
    return observer;
  }

  // Invokes a callback function with the "report" exception behavior (https://webidl.spec.whatwg.org/#invoke-a-callback-function)
  function invokeAndReport(callback, value) {
    try {
      callback(value);
    } catch (error) {
      reportException(error);
    }
  }

  function invokeWithoutArgumentAndReport(callback) {
    try {
      callback();
    } catch (error) {
      reportException(error);
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Subscriber (https://wicg.github.io/observable/#subscriber-api)
  // ------------------------------------------------------------------------------------------------------------------

  // https://wicg.github.io/observable/#internal-observer: the error steps default to the default error algorithm. An observer
  // subscribes once, or once the previous subscription is closed (see flatMap()): subscriber is the one of its subscription, and
  // removeAbortAlgorithm removes the algorithm that the subscription added to the signal of its options.
  function newInternalObserver() {
    const observer = ObjectCreate(null);
    observer.next = noop;
    observer.error = reportException;
    observer.complete = noop;
    observer.removeAbortAlgorithm = noop;
    observer.subscriber = undefined;
    return observer;
  }

  class Subscriber {
    constructor() {
      throw new TypeError_('Illegal constructor');
    }

    next(value) {
      const subscriber = thisRecord(this, 'Subscriber');
      requireArguments(arguments.length, 1, "next' on 'Subscriber");
      subscriberNext(subscriber, value);
    }

    error(error) {
      const subscriber = thisRecord(this, 'Subscriber');
      requireArguments(arguments.length, 1, "error' on 'Subscriber");
      subscriberError(subscriber, error);
    }

    complete() {
      subscriberComplete(thisRecord(this, 'Subscriber'));
    }

    addTeardown(teardown) {
      const subscriber = thisRecord(this, 'Subscriber');
      requireArguments(arguments.length, 1, "addTeardown' on 'Subscriber");
      convertCallback(teardown, 'The teardown');
      if (!isFullyActive()) return;
      if (subscriber.active) {
        addTeardown(subscriber, teardown);
      } else {
        invokeWithoutArgumentAndReport(teardown);
      }
    }

    get active() { return thisRecord(this, 'Subscriber').active; }

    get signal() { return subscriberSignal(thisRecord(this, 'Subscriber')); }
  }

  defineInterface(Subscriber, 'Subscriber');

  // The reason of the subscriptions that are active, or closed without a reason
  const noReason = ObjectCreate(null);

  // The record of a Subscriber. The operators create many of them (flatMap() subscribes for each value): what most subscriptions
  // do not use is created when it is first used (the Subscriber object, the teardowns, the controller).
  function createSubscriber(observable, internalObserver) {
    const subscriber = ObjectCreate(null);
    subscriber.kind = 'Subscriber';
    subscriber.observable = observable;
    subscriber.observers = [internalObserver];
    subscriber.teardowns = undefined;
    subscriber.controller = undefined;
    subscriber.iteratorRecord = undefined;
    subscriber.active = true;
    subscriber.reason = noReason;
    return subscriber;
  }

  function addTeardown(subscriber, teardown) {
    if (subscriber.teardowns === undefined) subscriber.teardowns = [];
    push(subscriber.teardowns, teardown);
  }

  // The signal of the subscription controller. The controller is created when its signal is first used: most subscriptions (e.g.
  // the inner ones of flatMap()) never use it.
  function subscriberSignal(subscriber) {
    if (subscriber.controller === undefined) {
      subscriber.controller = newAbortController();
      if (!subscriber.active) abortSubscriptionController(subscriber);
    }

    return controllerSignal(subscriber.controller);
  }

  function abortSubscriptionController(subscriber) {
    if (subscriber.reason !== noReason) {
      signalAbort(subscriber.controller, subscriber.reason);
    } else {
      signalAbortWithoutReason(subscriber.controller);
    }
  }

  // https://wicg.github.io/observable/#dom-subscriber-next
  function subscriberNext(subscriber, value) {
    if (!subscriber.active || !isFullyActive()) return;

    // A copy of the observers: a next steps can subscribe another observer
    let observers = subscriber.observers;
    if (observers.length === 1) {
      observers[0].next(value);
      return;
    }

    observers = copy(observers);
    for (let i = 0; i < observers.length; i++) {
      observers[i].next(value);
    }
  }

  // https://wicg.github.io/observable/#dom-subscriber-error
  function subscriberError(subscriber, error) {
    if (!subscriber.active) {
      reportException(error);
      return;
    }

    if (!isFullyActive()) return;
    closeSubscription(subscriber, error);
    let observers = subscriber.observers;
    if (observers.length === 1) {
      observers[0].error(error);
      return;
    }

    observers = copy(observers);
    for (let i = 0; i < observers.length; i++) {
      observers[i].error(error);
    }
  }

  // https://wicg.github.io/observable/#dom-subscriber-complete
  function subscriberComplete(subscriber) {
    if (!subscriber.active || !isFullyActive()) return;
    closeSubscription(subscriber, noReason);
    let observers = subscriber.observers;
    if (observers.length === 1) {
      observers[0].complete();
      return;
    }

    observers = copy(observers);
    for (let i = 0; i < observers.length; i++) {
      observers[i].complete();
    }
  }

  // https://wicg.github.io/observable/#close-a-subscription
  function closeSubscription(subscriber, reason) {
    if (!subscriber.active) return;
    if (subscriber.iteratorRecord !== undefined && !subscriber.iteratorRecord.done) closeIteratorOnAbort(subscriber, subscriber.iteratorRecord);
    subscriber.active = false;
    subscriber.reason = reason;

    // The signals of the observers have nothing to abort anymore: their algorithms would keep the subscription in memory as
    // long as the signals (e.g. the signal of a component, or of an outer subscription)
    const closedObservers = subscriber.observers;
    for (let i = 0; i < closedObservers.length; i++) closedObservers[i].removeAbortAlgorithm();

    // The weak subscriber of the Observable is shared only while it is active: an inactive one does not keep its observers alive
    if (subscriber.observable.weakSubscriber === subscriber) subscriber.observable.weakSubscriber = null;
    if (subscriber.controller !== undefined) abortSubscriptionController(subscriber);

    const teardowns = subscriber.teardowns;
    if (teardowns === undefined) return;
    for (let i = teardowns.length - 1; i >= 0; i--) {
      // A teardown can make the document inactive
      if (!isFullyActive()) return;
      invokeWithoutArgumentAndReport(teardowns[i]);
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Observable (https://wicg.github.io/observable/#observable-api)
  // ------------------------------------------------------------------------------------------------------------------

  class Observable {
    constructor(callback) {
      requireArguments(arguments.length, 1, "construct 'Observable");
      convertCallback(callback, 'The subscribe callback');
      const observable = createObservableRecord(callback, undefined, undefined);
      observable.object = this;
      setRecord(this, observable);
    }

    subscribe(observer = undefined, options = undefined) {
      const observable = thisRecord(this, 'Observable');
      const internalObserver = convertObserverUnion(observer);
      const subscribeOptions = convertSubscribeOptions(options);
      subscribeTo(observable, internalObserver, subscribeOptions);
    }

    static from(value) {
      requireArguments(arguments.length, 1, "from' on 'Observable");
      return observableObject(convertToObservable(value));
    }

    takeUntil(value) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "takeUntil' on 'Observable");
      return takeUntil(sourceObservable, convertToObservable(value));
    }

    map(mapper) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "map' on 'Observable");
      return map(sourceObservable, convertCallback(mapper, 'The mapper'));
    }

    filter(predicate) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "filter' on 'Observable");
      return filter(sourceObservable, convertCallback(predicate, 'The predicate'));
    }

    take(amount) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "take' on 'Observable");
      return take(sourceObservable, convertUnsignedLongLong(amount));
    }

    drop(amount) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "drop' on 'Observable");
      return drop(sourceObservable, convertUnsignedLongLong(amount));
    }

    flatMap(mapper) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "flatMap' on 'Observable");
      return flatMap(sourceObservable, convertCallback(mapper, 'The mapper'));
    }

    switchMap(mapper) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "switchMap' on 'Observable");
      return switchMap(sourceObservable, convertCallback(mapper, 'The mapper'));
    }

    inspect(inspectorUnion = undefined) {
      const sourceObservable = thisRecord(this, 'Observable');
      return inspect(sourceObservable, inspectorUnion);
    }

    catch(callback) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "catch' on 'Observable");
      return catchOperator(sourceObservable, convertCallback(callback, 'The callback'));
    }

    finally(callback) {
      const sourceObservable = thisRecord(this, 'Observable');
      requireArguments(arguments.length, 1, "finally' on 'Observable");
      return finallyOperator(sourceObservable, convertCallback(callback, 'The callback'));
    }

    toArray(options = undefined) {
      return promiseOperation(() => toArray(thisRecord(this, 'Observable'), convertSubscribeOptions(options)));
    }

    forEach(callback, options = undefined) {
      const count = arguments.length;
      return promiseOperation(() => {
        const observable = thisRecord(this, 'Observable');
        requireArguments(count, 1, "forEach' on 'Observable");
        return forEach(observable, convertCallback(callback, 'The callback'), convertSubscribeOptions(options));
      });
    }

    every(predicate, options = undefined) {
      const count = arguments.length;
      return promiseOperation(() => {
        const observable = thisRecord(this, 'Observable');
        requireArguments(count, 1, "every' on 'Observable");
        return every(observable, convertCallback(predicate, 'The predicate'), convertSubscribeOptions(options));
      });
    }

    first(options = undefined) {
      return promiseOperation(() => first(thisRecord(this, 'Observable'), convertSubscribeOptions(options)));
    }

    last(options = undefined) {
      return promiseOperation(() => last(thisRecord(this, 'Observable'), convertSubscribeOptions(options)));
    }

    find(predicate, options = undefined) {
      const count = arguments.length;
      return promiseOperation(() => {
        const observable = thisRecord(this, 'Observable');
        requireArguments(count, 1, "find' on 'Observable");
        return find(observable, convertCallback(predicate, 'The predicate'), convertSubscribeOptions(options));
      });
    }

    some(predicate, options = undefined) {
      const count = arguments.length;
      return promiseOperation(() => {
        const observable = thisRecord(this, 'Observable');
        requireArguments(count, 1, "some' on 'Observable");
        return some(observable, convertCallback(predicate, 'The predicate'), convertSubscribeOptions(options));
      });
    }

    reduce(reducer, initialValue = undefined, options = undefined) {
      const count = arguments.length;
      return promiseOperation(() => {
        const observable = thisRecord(this, 'Observable');
        requireArguments(count, 1, "reduce' on 'Observable");
        convertCallback(reducer, 'The reducer');
        // An optional argument whose value is undefined is missing (https://webidl.spec.whatwg.org/#es-overloads)
        const hasInitialValue = initialValue !== undefined;
        return reduce(observable, reducer, hasInitialValue, initialValue, convertSubscribeOptions(options));
      });
    }
  }

  defineInterface(Observable, 'Observable');

  // A new Observable whose subscribe callback is a set of steps that take a subscriber, and the source given here
  function createNativeObservable(steps, source) {
    return createObservableRecord(undefined, steps, source);
  }

  function createObservableRecord(callback, nativeCallback, source) {
    const observable = ObjectCreate(null);
    observable.kind = 'Observable';
    observable.object = undefined;
    observable.callback = callback;
    observable.nativeCallback = nativeCallback;
    observable.source = source;
    observable.weakSubscriber = null;
    return observable;
  }

  // The Observable object of a record, created when it is given to the page (not for the inner Observables of the operators)
  function observableObject(observable) {
    if (observable.object === undefined) observable.object = setRecord(ObjectCreate(Observable.prototype), observable);
    return observable.object;
  }

  // The observer of an operator that passes the values, the error and the completion to a subscriber
  function passThroughObserver(subscriber) {
    const observer = newInternalObserver();
    observer.next = (value) => subscriberNext(subscriber, value);
    observer.error = (error) => subscriberError(subscriber, error);
    observer.complete = () => subscriberComplete(subscriber);
    return observer;
  }

  // hasAbortAlgorithm: whether the caller has its own abort algorithm, which removes the observer
  function signalOptions(signal, hasAbortAlgorithm = false) {
    const options = ObjectCreate(null);
    options.signal = signal;
    options.hasAbortAlgorithm = hasAbortAlgorithm;
    return options;
  }

  // https://wicg.github.io/observable/#observable-subscribe-to-an-observable
  function subscribeTo(observable, internalObserver, options) {
    if (!isFullyActive()) return;

    // A subscription of an Observable whose producer is still active shares the subscriber of the producer
    const signal = options.signal;
    const existing = observable.weakSubscriber;
    if (existing !== null && existing.active) {
      push(existing.observers, internalObserver);
      internalObserver.subscriber = existing;
      if (signal !== undefined) {
        if (isAborted(signal)) {
          remove(existing.observers, internalObserver);
        } else if (!options.hasAbortAlgorithm) {
          internalObserver.removeAbortAlgorithm = addAbortAlgorithm(signal, () => removeObserver(existing, internalObserver, signal));
        }
      }

      return;
    }

    const subscriber = createSubscriber(observable, internalObserver);
    internalObserver.subscriber = subscriber;
    observable.weakSubscriber = subscriber;
    if (signal !== undefined) {
      if (isAborted(signal)) {
        closeSubscription(subscriber, abortReason(signal));
      } else if (!options.hasAbortAlgorithm) {
        internalObserver.removeAbortAlgorithm = addAbortAlgorithm(signal, () => removeObserver(subscriber, internalObserver, signal));
      }
    }

    if (observable.callback !== undefined) {
      try {
        const callback = observable.callback;
        callback(setRecord(ObjectCreate(Subscriber.prototype), subscriber));
      } catch (error) {
        subscriberError(subscriber, error);
      }
    } else {
      observable.nativeCallback(subscriber, observable.source);
    }
  }

  function removeObserver(subscriber, internalObserver, signal) {
    if (!subscriber.active) return;
    remove(subscriber.observers, internalObserver);
    if (subscriber.observers.length === 0) closeSubscription(subscriber, abortReason(signal));
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Conversion to an Observable (https://wicg.github.io/observable/#convert-to-an-observable)
  // ------------------------------------------------------------------------------------------------------------------

  // https://tc39.es/ecma262/#sec-getmethod
  function getMethod(value, key) {
    const method = value[key];
    if (method === undefined || method === null) return undefined;
    if (typeof method !== 'function') throw new TypeError_(`The ${typeof key === 'symbol' ? key.description : key} method is not callable`);
    return method;
  }

  // The next method of an async iterator is read by the first IteratorNext: the errors of its getter reject the promise
  // of the next value, with microtask timing, like the other errors of the async iteration
  function createIteratorRecord(iterator, lazyNextMethod = false) {
    if (!isObject(iterator)) throw new TypeError_('The iterator is not an object');
    const record = ObjectCreate(null);
    record.iterator = iterator;
    record.hasNextMethod = !lazyNextMethod;
    record.nextMethod = lazyNextMethod ? undefined : iterator.next;
    record.done = false;
    return record;
  }

  // https://tc39.es/ecma262/#sec-getiterator
  function getIterator(value, async) {
    if (async) {
      const method = getMethod(value, SymbolAsyncIterator);
      if (method === undefined) {
        const syncMethod = getMethod(value, SymbolIterator);
        if (syncMethod === undefined) throw new TypeError_('The object is not iterable');
        return createAsyncFromSyncIterator(createIteratorRecord(call(syncMethod, value)));
      }

      return createIteratorRecord(call(method, value), true);
    }

    const method = getMethod(value, SymbolIterator);
    if (method === undefined) throw new TypeError_('The object is not iterable');
    return createIteratorRecord(call(method, value));
  }

  // https://tc39.es/ecma262/#sec-iteratornext
  function iteratorNext(record) {
    let result;
    try {
      if (!record.hasNextMethod) {
        record.nextMethod = record.iterator.next;
        record.hasNextMethod = true;
      }

      result = call(record.nextMethod, record.iterator);
    } catch (error) {
      record.done = true;
      throw error;
    }

    return result;
  }

  // https://tc39.es/ecma262/#sec-iteratorclose with a normal completion: the errors are thrown
  function iteratorClose(record) {
    const returnMethod = getMethod(record.iterator, 'return');
    if (returnMethod === undefined) return;
    const result = apply(returnMethod, record.iterator, []);
    if (!isObject(result)) throw new TypeError_('The result of the iterator return() method is not an Object');
  }

  // https://webidl.spec.whatwg.org/#async-iterator-close: the return() method is called with the reason, and its errors
  // reject a promise that nobody handles
  function asyncIteratorClose(record, reason) {
    let result;
    try {
      const returnMethod = getMethod(record.iterator, 'return');
      if (returnMethod === undefined) return;
      result = apply(returnMethod, record.iterator, [reason]);
    } catch (error) {
      promiseRejectedWith(error);
      return;
    }

    performPromiseThen(promiseResolvedWith(result), (value) => {
      if (!isObject(value)) throw new TypeError_('The result of the async iterator return() method is not an Object');
    });
  }

  function createIterResultObject(value, done) {
    return { value, done };
  }

  // https://tc39.es/ecma262/#sec-createasyncfromsynciterator
  function createAsyncFromSyncIterator(syncRecord) {
    const syncIterator = syncRecord.iterator;
    const syncNextMethod = syncRecord.nextMethod;
    const closeSyncIterator = () => {
      try {
        const returnMethod = syncIterator.return;
        if (returnMethod !== undefined && returnMethod !== null) apply(returnMethod, syncIterator, []);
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
      next(value) {
        return promiseOperation(() => {
          const result = arguments.length > 0 ? apply(syncNextMethod, syncIterator, [value]) : apply(syncNextMethod, syncIterator, []);
          if (!isObject(result)) throw new TypeError_('The iterator result is not an object');
          return continuation(result, true);
        });
      },
      return(value) {
        return promiseOperation(() => {
          const returnMethod = syncIterator.return;
          if (returnMethod === undefined || returnMethod === null) return promiseResolvedWith(createIterResultObject(value, true));
          const result = arguments.length > 0 ? apply(returnMethod, syncIterator, [value]) : apply(returnMethod, syncIterator, []);
          if (!isObject(result)) throw new TypeError_('The result of the iterator return() method is not an Object');
          return continuation(result, false);
        });
      },
    };
    return createIteratorRecord(asyncIterator);
  }

  // https://wicg.github.io/observable/#convert-to-an-observable: returns the record of the Observable
  function convertToObservable(value) {
    if (!isObject(value)) throw new TypeError_('The value cannot be converted to an Observable');
    const existing = getRecord(value, 'Observable');
    if (existing !== undefined) return existing;

    // From async iterable
    const asyncIteratorMethod = getMethod(value, SymbolAsyncIterator);
    if (asyncIteratorMethod !== undefined) {
      return createNativeObservable((subscriber) => {
        const signal = subscriberSignal(subscriber);
        if (isAborted(signal)) return;
        let iteratorRecord;
        try {
          iteratorRecord = getIterator(value, true);
        } catch (error) {
          subscriberError(subscriber, error);
          return;
        }

        if (isAborted(signal)) return;
        // The iterator is not closed when the iteration has completed
        addAbortAlgorithm(signal, () => {
          if (!iteratorRecord.done) asyncIteratorClose(iteratorRecord, abortReason(signal));
        });
        asyncIterableNext(subscriber, iteratorRecord);
      });
    }

    // From iterable
    const iteratorMethod = getMethod(value, SymbolIterator);
    if (iteratorMethod !== undefined) {
      return createNativeObservable(subscribeToIterable, value);
    }

    // From Promise
    if (isPromise(value)) {
      return createNativeObservable((subscriber) => {
        uponPromise(value, (v) => {
          subscriberNext(subscriber, v);
          subscriberComplete(subscriber);
        }, (reason) => subscriberError(subscriber, reason));
      });
    }

    throw new TypeError_('The value cannot be converted to an Observable');
  }

  // The subscribe steps of the conversion of an iterable
  function subscribeToIterable(subscriber, value) {
    if (!subscriber.active) return;
    let iteratorRecord;
    try {
      iteratorRecord = getIterator(value, false);
    } catch (error) {
      subscriberError(subscriber, error);
      return;
    }

    if (!subscriber.active) return;
    subscriber.iteratorRecord = iteratorRecord;
    while (true) {
      let done;
      let nextValue;
      try {
        // https://tc39.es/ecma262/#sec-iteratorstepvalue
        const result = iteratorNext(iteratorRecord);
        if (!isObject(result)) {
          iteratorRecord.done = true;
          throw new TypeError_('The iterator result is not an object');
        }

        try {
          done = !!result.done;
          if (!done) nextValue = result.value;
        } catch (error) {
          iteratorRecord.done = true;
          throw error;
        }
      } catch (error) {
        subscriberError(subscriber, error);
        break;
      }

      if (done) {
        iteratorRecord.done = true;
        subscriberComplete(subscriber);
        return;
      }

      subscriberNext(subscriber, nextValue);
      if (!subscriber.active) break;
    }
  }

  // The abort algorithm closes the iterator. It is added when the subscription is closed, and only when the iteration has not
  // completed: the abort of a completed subscription does not close the iterator.
  function closeIteratorOnAbort(subscriber, iteratorRecord) {
    addAbortAlgorithm(subscriberSignal(subscriber), () => iteratorClose(iteratorRecord));
  }

  // https://tc39.es/ecma262/#sec-ispromise: when the host cannot read the internal slot, a call of then() checks it. The promise
  // that then() returns is handled, or the rejection of the value would be reported although an observer handles it.
  function isPromise(value) {
    if (hostIsPromise !== null) return hostIsPromise(value);
    try {
      performPromiseThen(performPromiseThen(value, undefined, undefined), undefined, noop);
      return true;
    } catch {
      return false;
    }
  }

  // The nextAlgorithm of the conversion of an async iterable
  function asyncIterableNext(subscriber, iteratorRecord) {
    if (!subscriber.active) return;
    let nextPromise;
    try {
      nextPromise = promiseResolvedWith(iteratorNext(iteratorRecord));
    } catch (error) {
      nextPromise = promiseRejectedWith(error);
    }

    uponPromise(nextPromise, (iteratorResult) => {
      if (!isObject(iteratorResult)) {
        subscriberError(subscriber, new TypeError_('The iterator result is not an object'));
        return;
      }

      let done;
      try {
        done = !!iteratorResult.done;
      } catch (error) {
        subscriberError(subscriber, error);
        return;
      }

      if (done) {
        iteratorRecord.done = true;
        subscriberComplete(subscriber);
        return;
      }

      let value;
      try {
        value = iteratorResult.value;
      } catch (error) {
        subscriberError(subscriber, error);
        return;
      }

      subscriberNext(subscriber, value);
      asyncIterableNext(subscriber, iteratorRecord);
    }, (reason) => subscriberError(subscriber, reason));
  }

  // Converts the result of a callback to an Observable, or errors the subscriber
  function tryConvertToObservable(subscriber, value) {
    try {
      return convertToObservable(value);
    } catch (error) {
      subscriberError(subscriber, error);
      return undefined;
    }
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Observable-returning operators (https://wicg.github.io/observable/#observable-returning-operators)
  // ------------------------------------------------------------------------------------------------------------------

  function takeUntil(sourceObservable, notifier) {
    return observableObject(createNativeObservable((subscriber) => {
      const notifierObserver = newInternalObserver();
      notifierObserver.next = () => subscriberComplete(subscriber);
      notifierObserver.error = () => subscriberComplete(subscriber);
      const options = signalOptions(subscriberSignal(subscriber));
      subscribeTo(notifier, notifierObserver, options);
      if (!subscriber.active) return;
      subscribeTo(sourceObservable, passThroughObserver(subscriber), options);
    }));
  }

  function map(sourceObservable, mapper) {
    return observableObject(createNativeObservable((subscriber) => {
      let idx = 0;
      const sourceObserver = passThroughObserver(subscriber);
      sourceObserver.next = (value) => {
        let mappedValue;
        try {
          mappedValue = mapper(value, idx);
        } catch (error) {
          subscriberError(subscriber, error);
          return;
        }

        idx++;
        subscriberNext(subscriber, mappedValue);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  function filter(sourceObservable, predicate) {
    return observableObject(createNativeObservable((subscriber) => {
      let idx = 0;
      const sourceObserver = passThroughObserver(subscriber);
      sourceObserver.next = (value) => {
        let matches;
        try {
          matches = !!predicate(value, idx);
        } catch (error) {
          subscriberError(subscriber, error);
          return;
        }

        idx++;
        if (matches) subscriberNext(subscriber, value);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  function take(sourceObservable, amount) {
    return observableObject(createNativeObservable((subscriber) => {
      let remaining = amount;
      if (remaining === 0) {
        subscriberComplete(subscriber);
        return;
      }

      const sourceObserver = passThroughObserver(subscriber);
      sourceObserver.next = (value) => {
        subscriberNext(subscriber, value);
        remaining--;
        if (remaining === 0) subscriberComplete(subscriber);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  function drop(sourceObservable, amount) {
    return observableObject(createNativeObservable((subscriber) => {
      let remaining = amount;
      const sourceObserver = passThroughObserver(subscriber);
      sourceObserver.next = (value) => {
        if (remaining > 0) {
          remaining--;
          return;
        }

        subscriberNext(subscriber, value);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  function flatMap(sourceObservable, mapper) {
    return observableObject(createNativeObservable((subscriber) => {
      const state = ObjectCreate(null);
      state.idx = 0;
      state.outerSubscriptionHasCompleted = false;
      state.queue = [];
      state.queueHead = 0;
      state.activeInnerSubscription = false;
      state.innerObserver = undefined;
      state.innerOptions = undefined;
      state.subscribing = false;
      state.completed = false;
      const sourceObserver = newInternalObserver();
      sourceObserver.next = (value) => {
        if (state.activeInnerSubscription) {
          push(state.queue, value);
        } else {
          state.activeInnerSubscription = true;
          flatMapProcessNextValue(value, subscriber, mapper, state);
        }
      };
      sourceObserver.error = (error) => subscriberError(subscriber, error);
      sourceObserver.complete = () => {
        state.outerSubscriptionHasCompleted = true;
        if (!state.activeInnerSubscription && state.queue.length === state.queueHead) subscriberComplete(subscriber);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  // https://wicg.github.io/observable/#flatmap-process-next-value-steps: the steps process the next value of the queue when the
  // inner Observable completes. When it completes while it is subscribed to (e.g. an array), a loop processes the next value:
  // a recursion would need one level of the call stack per value.
  function flatMapProcessNextValue(value, subscriber, mapper, state) {
    if (flatMapSubscribe(value, subscriber, mapper, state)) flatMapProcessQueue(subscriber, mapper, state);
  }

  // Processes the queue when an inner Observable is complete, until one is not complete once it is subscribed to
  function flatMapProcessQueue(subscriber, mapper, state) {
    let nextValue;
    do {
      if (state.queue.length === state.queueHead) {
        state.activeInnerSubscription = false;
        if (state.outerSubscriptionHasCompleted) subscriberComplete(subscriber);
        return;
      }

      nextValue = state.queue[state.queueHead];
      state.queue[state.queueHead] = undefined;
      state.queueHead++;
      if (state.queueHead === state.queue.length) {
        state.queue = [];
        state.queueHead = 0;
      }
    } while (flatMapSubscribe(nextValue, subscriber, mapper, state));
  }

  // Subscribes to the inner Observable of a value. Returns whether it is already complete.
  function flatMapSubscribe(value, subscriber, mapper, state) {
    let mappedResult;
    try {
      mappedResult = mapper(value, state.idx);
    } catch (error) {
      subscriberError(subscriber, error);
      return false;
    }

    state.idx++;
    const innerObservable = tryConvertToObservable(subscriber, mappedResult);
    if (innerObservable === undefined) return false;
    if (state.innerObserver === undefined) createFlatMapInnerObserver(subscriber, mapper, state);
    state.subscribing = true;
    state.completed = false;
    subscribeTo(innerObservable, state.innerObserver, state.innerOptions);
    state.subscribing = false;
    return state.completed;
  }

  // The inner Observables are subscribed to one after the other: their subscriptions share an observer, and the abort algorithm
  // that removes it (each value would need its own closures otherwise, which are most of the cost of its subscription)
  function createFlatMapInnerObserver(subscriber, mapper, state) {
    const innerObserver = newInternalObserver();
    innerObserver.next = (value) => subscriberNext(subscriber, value);
    innerObserver.error = (error) => subscriberError(subscriber, error);
    innerObserver.complete = () => {
      innerObserver.subscriber = undefined;
      state.completed = true;
      if (!state.subscribing) flatMapProcessQueue(subscriber, mapper, state);
    };
    const signal = subscriberSignal(subscriber);
    addAbortAlgorithm(signal, () => {
      if (innerObserver.subscriber !== undefined) removeObserver(innerObserver.subscriber, innerObserver, signal);
    });
    state.innerObserver = innerObserver;
    state.innerOptions = signalOptions(signal, true);
  }

  function switchMap(sourceObservable, mapper) {
    return observableObject(createNativeObservable((subscriber) => {
      const state = ObjectCreate(null);
      state.idx = 0;
      state.outerSubscriptionHasCompleted = false;
      state.activeInnerAbortController = null;
      const sourceObserver = newInternalObserver();
      sourceObserver.next = (value) => {
        if (state.activeInnerAbortController !== null) signalAbortWithoutReason(state.activeInnerAbortController);
        state.activeInnerAbortController = newAbortController();
        switchMapProcessNextValue(value, subscriber, mapper, state);
      };
      sourceObserver.error = (error) => subscriberError(subscriber, error);
      sourceObserver.complete = () => {
        state.outerSubscriptionHasCompleted = true;
        if (state.activeInnerAbortController === null) subscriberComplete(subscriber);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  // https://wicg.github.io/observable/#switchmap-process-next-value-steps
  function switchMapProcessNextValue(value, subscriber, mapper, state) {
    let mappedResult;
    try {
      mappedResult = mapper(value, state.idx);
    } catch (error) {
      subscriberError(subscriber, error);
      return;
    }

    state.idx++;
    const innerObservable = tryConvertToObservable(subscriber, mappedResult);
    if (innerObservable === undefined) return;
    const innerObserver = newInternalObserver();
    innerObserver.next = (v) => subscriberNext(subscriber, v);
    innerObserver.error = (error) => subscriberError(subscriber, error);
    innerObserver.complete = () => {
      if (state.outerSubscriptionHasCompleted) {
        subscriberComplete(subscriber);
      } else {
        state.activeInnerAbortController = null;
      }
    };
    const signal = dependentSignal([controllerSignal(state.activeInnerAbortController), subscriberSignal(subscriber)]);
    subscribeTo(innerObservable, innerObserver, signalOptions(signal));
  }

  function inspect(sourceObservable, inspectorUnion) {
    let subscribeCallback;
    let nextCallback;
    let errorCallback;
    let completeCallback;
    let abortCallback;
    if (typeof inspectorUnion === 'function') {
      nextCallback = inspectorUnion;
    } else {
      convertDictionary(inspectorUnion, 'inspectorUnion');
      // The members of a dictionary are read in lexicographical order
      abortCallback = convertOptionalCallback(getMember(inspectorUnion, 'abort'), "The 'abort' member of the inspector");
      completeCallback = convertOptionalCallback(getMember(inspectorUnion, 'complete'), "The 'complete' member of the inspector");
      errorCallback = convertOptionalCallback(getMember(inspectorUnion, 'error'), "The 'error' member of the inspector");
      nextCallback = convertOptionalCallback(getMember(inspectorUnion, 'next'), "The 'next' member of the inspector");
      subscribeCallback = convertOptionalCallback(getMember(inspectorUnion, 'subscribe'), "The 'subscribe' member of the inspector");
    }

    return observableObject(createNativeObservable((subscriber) => {
      if (subscribeCallback !== undefined) {
        try {
          subscribeCallback();
        } catch (error) {
          subscriberError(subscriber, error);
          return;
        }
      }

      const signal = subscriberSignal(subscriber);
      let removeAbortAlgorithm = noop;
      if (abortCallback !== undefined) {
        removeAbortAlgorithm = addAbortAlgorithm(signal, () => invokeAndReport(abortCallback, abortReason(signal)));
      }

      const sourceObserver = newInternalObserver();
      sourceObserver.next = (value) => {
        if (nextCallback !== undefined) {
          try {
            nextCallback(value);
          } catch (error) {
            removeAbortAlgorithm();
            subscriberError(subscriber, error);
            return;
          }
        }

        subscriberNext(subscriber, value);
      };
      sourceObserver.error = (error) => {
        removeAbortAlgorithm();
        if (errorCallback !== undefined) {
          try {
            errorCallback(error);
          } catch (e) {
            subscriberError(subscriber, e);
            return;
          }
        }

        subscriberError(subscriber, error);
      };
      sourceObserver.complete = () => {
        removeAbortAlgorithm();
        if (completeCallback !== undefined) {
          try {
            completeCallback();
          } catch (error) {
            subscriberError(subscriber, error);
            return;
          }
        }

        subscriberComplete(subscriber);
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(signal));
    }));
  }

  function catchOperator(sourceObservable, callback) {
    return observableObject(createNativeObservable((subscriber) => {
      const sourceObserver = passThroughObserver(subscriber);
      sourceObserver.error = (error) => {
        let result;
        try {
          result = callback(error);
        } catch (e) {
          subscriberError(subscriber, e);
          return;
        }

        const innerObservable = tryConvertToObservable(subscriber, result);
        if (innerObservable === undefined) return;
        subscribeTo(innerObservable, passThroughObserver(subscriber), signalOptions(subscriberSignal(subscriber)));
      };
      subscribeTo(sourceObservable, sourceObserver, signalOptions(subscriberSignal(subscriber)));
    }));
  }

  function finallyOperator(sourceObservable, callback) {
    return observableObject(createNativeObservable((subscriber) => {
      // https://wicg.github.io/observable/#dom-subscriber-addteardown
      if (isFullyActive()) {
        if (subscriber.active) {
          addTeardown(subscriber, callback);
        } else {
          invokeWithoutArgumentAndReport(callback);
        }
      }

      subscribeTo(sourceObservable, passThroughObserver(subscriber), signalOptions(subscriberSignal(subscriber)));
    }));
  }

  // ------------------------------------------------------------------------------------------------------------------
  // Promise-returning operators (https://wicg.github.io/observable/#promise-returning-operators)
  // ------------------------------------------------------------------------------------------------------------------

  // Rejects the promise when the signal aborts, unless it is settled; returns false when the signal is already aborted
  function rejectOnAbort(p, signal) {
    if (isAborted(signal)) {
      p.reject(abortReason(signal));
      return false;
    }

    const { resolve, reject } = p;
    const removeAbortAlgorithm = addAbortAlgorithm(signal, () => reject(abortReason(signal)));
    p.resolve = (value) => {
      removeAbortAlgorithm();
      resolve(value);
    };
    p.reject = (error) => {
      removeAbortAlgorithm();
      reject(error);
    };
    return true;
  }

  // The internal options of the operators that can stop the subscription: a signal dependent on a controller of the
  // operator and on the signal of the options
  function internalOptions(controller, options) {
    const signals = [controllerSignal(controller)];
    if (options.signal !== undefined) push(signals, options.signal);
    return signalOptions(dependentSignal(signals));
  }

  function toArray(observable, options) {
    const p = newPromise();
    if (options.signal !== undefined && !rejectOnAbort(p, options.signal)) return p.promise;
    const values = [];
    const observer = newInternalObserver();
    observer.next = (value) => push(values, value);
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.resolve(values);
    subscribeTo(observable, observer, options);
    return p.promise;
  }

  function forEach(observable, callback, options) {
    const p = newPromise();
    const visitorCallbackController = newAbortController();
    const internal = internalOptions(visitorCallbackController, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    let idx = 0;
    const observer = newInternalObserver();
    observer.next = (value) => {
      try {
        callback(value, idx);
      } catch (error) {
        p.reject(error);
        signalAbort(visitorCallbackController, error);
        return;
      }

      idx++;
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.resolve(undefined);
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  function every(observable, predicate, options) {
    const p = newPromise();
    const controller = newAbortController();
    const internal = internalOptions(controller, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    let idx = 0;
    const observer = newInternalObserver();
    observer.next = (value) => {
      let passed;
      try {
        passed = !!predicate(value, idx);
      } catch (error) {
        p.reject(error);
        signalAbort(controller, error);
        return;
      }

      idx++;
      if (!passed) {
        p.resolve(false);
        signalAbortWithoutReason(controller);
      }
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.resolve(true);
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  function first(observable, options) {
    const p = newPromise();
    const controller = newAbortController();
    const internal = internalOptions(controller, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    const observer = newInternalObserver();
    observer.next = (value) => {
      p.resolve(value);
      signalAbortWithoutReason(controller);
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.reject(new RangeError_('No values in Observable'));
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  function last(observable, options) {
    const p = newPromise();
    if (options.signal !== undefined && !rejectOnAbort(p, options.signal)) return p.promise;
    let lastValue;
    let hasLastValue = false;
    const observer = newInternalObserver();
    observer.next = (value) => {
      hasLastValue = true;
      lastValue = value;
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => {
      if (hasLastValue) {
        p.resolve(lastValue);
      } else {
        p.reject(new RangeError_('No values in Observable'));
      }
    };
    subscribeTo(observable, observer, options);
    return p.promise;
  }

  function find(observable, predicate, options) {
    const p = newPromise();
    const controller = newAbortController();
    const internal = internalOptions(controller, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    let idx = 0;
    const observer = newInternalObserver();
    observer.next = (value) => {
      let passed;
      try {
        passed = !!predicate(value, idx);
      } catch (error) {
        p.reject(error);
        signalAbort(controller, error);
        return;
      }

      idx++;
      if (passed) {
        p.resolve(value);
        signalAbortWithoutReason(controller);
      }
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.resolve(undefined);
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  function some(observable, predicate, options) {
    const p = newPromise();
    const controller = newAbortController();
    const internal = internalOptions(controller, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    let idx = 0;
    const observer = newInternalObserver();
    observer.next = (value) => {
      let passed;
      try {
        passed = !!predicate(value, idx);
      } catch (error) {
        p.reject(error);
        signalAbort(controller, error);
        return;
      }

      idx++;
      if (passed) {
        p.resolve(true);
        signalAbortWithoutReason(controller);
      }
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => p.resolve(false);
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  function reduce(observable, reducer, hasInitialValue, initialValue, options) {
    const p = newPromise();
    const controller = newAbortController();
    const internal = internalOptions(controller, options);
    if (!rejectOnAbort(p, internal.signal)) return p.promise;
    let idx = 0;
    let hasAccumulator = hasInitialValue;
    let accumulator = initialValue;
    const observer = newInternalObserver();
    observer.next = (value) => {
      if (!hasAccumulator) {
        hasAccumulator = true;
        accumulator = value;
        idx++;
        return;
      }

      let result;
      try {
        result = reducer(accumulator, value, idx);
      } catch (error) {
        p.reject(error);
        signalAbort(controller, error);
        return;
      }

      idx++;
      accumulator = result;
    };
    observer.error = (error) => p.reject(error);
    observer.complete = () => {
      if (hasAccumulator) {
        p.resolve(accumulator);
      } else {
        p.reject(new TypeError_('No values in Observable and no initial value'));
      }
    };
    subscribeTo(observable, observer, internal);
    return p.promise;
  }

  // ------------------------------------------------------------------------------------------------------------------
  // EventTarget integration (https://wicg.github.io/observable/#event-target-integration)
  // ------------------------------------------------------------------------------------------------------------------

  // The steps of when(), called with an EventTarget (the brand check is done by the host)
  // The conversion of the arguments of when(), in the realm of the function (the current realm)
  function whenArguments(args) {
    requireArguments(args.length, 1, "when' on 'EventTarget");
    const type = `${args[0]}`;
    const options = args.length > 1 ? args[1] : undefined;
    convertDictionary(options, 'options');
    // The members of a dictionary are read in lexicographical order
    const capture = !!getMember(options, 'capture');
    const passiveValue = getMember(options, 'passive');
    const hasPassive = passiveValue !== undefined;
    const passive = !!passiveValue;
    return { type, capture, hasPassive, passive };
  }

  // The steps of when() after the conversion of its arguments, in the relevant realm of this: the Observable is created in that
  // realm, and its global object must be fully active
  function createWhenObservable(eventTarget, { type, capture, hasPassive, passive }) {
    if (!isFullyActive()) return undefined;
    return observableObject(createNativeObservable((subscriber) => {
      const signal = subscriberSignal(subscriber);
      if (isAborted(signal)) return;
      const listenerOptions = { capture, once: false, signal };
      if (hasPassive) listenerOptions.passive = passive;
      apply(addEventListener, eventTarget, [type, (event) => subscriberNext(subscriber, event), listenerOptions]);
    }));
  }

  // ------------------------------------------------------------------------------------------------------------------
  // WebIDL interface objects
  // ------------------------------------------------------------------------------------------------------------------

  // Makes the members of a class follow WebIDL: the operations and the attributes are enumerable, the class has a
  // @@toStringTag. The lengths of the functions are the number of required arguments: the optional arguments have a default value.
  function defineInterface(constructor, name) {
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

    defineProperty(prototype, SymbolToStringTag, { value: name, writable: false, enumerable: false, configurable: true });
  }

  return {
    Observable,
    Subscriber,
    whenArguments,
    createWhenObservable,
  };
});
