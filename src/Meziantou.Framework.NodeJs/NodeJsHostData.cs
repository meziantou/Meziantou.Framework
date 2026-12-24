namespace Meziantou.Framework.NodeJs;

internal static class NodeJsHostData
{
    // The script that the Node.js process runs. NodeJsHost writes it to the standard input of the process as it is, in UTF-8
    // without a byte order mark. A u8 literal is data of the assembly image (an RVA field): sending it allocates and copies
    // nothing. The script ends with a line break, so the literal ends with an empty line.
    internal static ReadOnlySpan<byte> BootstrapBytes => """
        // Bootstrap script executed by Meziantou.Framework.NodeJs.NodeJsHost.
        // It is read from the standard input with "--input-type=module", so dynamic imports are resolved relative to the working directory.
        // Messages are newline-delimited JSON exchanged over the local socket provided by the .NET host.
        const endpoint = process.env.MEZIANTOU_NODEJS_ENDPOINT;
        const token = process.env.MEZIANTOU_NODEJS_TOKEN;
        delete process.env.MEZIANTOU_NODEJS_ENDPOINT;
        delete process.env.MEZIANTOU_NODEJS_TOKEN;

        await startRuntime({ endpoint, token });

        // Runs the calls of the .NET host on the current thread: the main thread, or a worker thread when NodeJsHostOptions.WorkerThreads is set.
        // Worker threads evaluate the source code of this function, so it must not use anything declared outside of it, and it only uses dynamic imports,
        // which work whatever the module type of the code evaluated by a worker.
        async function startRuntime(config) {
            const { default: fs } = await import("node:fs");
            const { default: net } = await import("node:net");
            const { default: path } = await import("node:path");
            const { AsyncLocalStorage, AsyncResource, createHook, executionAsyncResource } = await import("node:async_hooks");
            const { createRequire } = await import("node:module");
            const { setImmediate } = await import("node:timers");
            const { pathToFileURL } = await import("node:url");
            const { Worker, parentPort } = await import("node:worker_threads");

            const { endpoint, token } = config;
            const isWorker = config.worker !== undefined;

            // Errors that are not related to a call (e.g. thrown by a timer callback) must not stop the thread, as it would fail all the calls in progress
            process.on("uncaughtException", error => logError("Uncaught exception:", error));
            process.on("unhandledRejection", reason => logError("Unhandled promise rejection:", reason));

            const AsyncFunction = (async function () { }).constructor;
            const nodeRequire = createRequire(path.join(process.cwd(), "/"));

            // Functions that compile code. They cannot be called by name, so a module, export, or member name cannot be used to run arbitrary code.
            const codeCompilingFunctions = new Set([
                Function,
                AsyncFunction,
                (function* () { }).constructor,
                (async function* () { }).constructor,
                globalThis.eval,
            ]);

            const canWriteRawJson = typeof JSON.rawJSON === "function";

            // The call whose code runs on the thread, when the calls are tracked (see startTracking). Its identifier is shared with the thread that answers the host
            // while the event loop is blocked: 0 when the event loop is idle, -1 for code that does not belong to a call.
            const idleCall = createTrackedCall(0n);
            const unattributedCode = createTrackedCall(-1n);

            // Code that a call runs synchronously with the resources of several other calls. It is never stopped, as only two identifiers are shared with the thread that answers the host.
            const sharedCode = createTrackedCall(-1n);
            const callSymbol = Symbol("MeziantouNodeJsCall");
            const compressionCallSymbol = Symbol("MeziantouNodeJsCompressionCall");
            const microtaskSymbol = Symbol("MeziantouNodeJsMicrotask");
            let tracking = false;

            // Connection with the host, created once everything is declared
            let socket;

            // The AbortSignal of the call whose code runs, aborted when the host cancels the call. The code of a call reads it from nodeJsHost.signal.
            const callSignal = new AsyncLocalStorage();

            // Aborts the AbortSignal of the calls in progress, by identifier
            const abortCallbacks = new Map();
            Object.defineProperty(globalThis, "nodeJsHost", {
                value: Object.freeze({
                    get signal() {
                        return callSignal.getStore();
                    },
                }),
                configurable: true,
                enumerable: false,
                writable: false,
            });

            // Values referenced by the .NET host (JSReference), by identifier
            const references = new Map();
            let nextReferenceId = 0;

            // Worker threads started for NodeJsHostOptions.WorkerThreads, by index
            let workerSlots = [];

            // Calls of .NET callbacks (JSCallback) waiting for their result, by identifier
            const pendingCallbackCalls = new Map();
            let nextCallbackCallId = 0;

            // Maximum number of characters given to the socket and not written yet, unless a single message is longer. The socket writes all of them at once,
            // which fails when they need more than 2 GB (up to 3 bytes per character).
            const MaxBufferedLength = 64 * 1024 * 1024;

            // Messages that exceed this limit, in the order they are sent
            let waitingMessages = [];

            // A .NET callback is kept by the host until its function is collected. Identifiers are never reused, so a release never removes a newer function.
            const callbackRegistry = new FinalizationRegistry(callback => {
                if (socket.writable) {
                    send({ type: "releaseCallback", callback });
                }
            });

            // JSON.stringify escapes a lone surrogate (e.g. a string cut in the middle of an emoji) as \udXXX, which System.Text.Json cannot convert to a string.
            // It is replaced by U+FFFD, as String.prototype.toWellFormed does. Valid surrogate pairs are not escaped, and a backslash preceded by an odd number of backslashes is not an escape.
            const loneSurrogateEscapePattern = /(?<!\\)((?:\\\\)*)\\ud[89a-f][0-9a-f]{2}/g;

            // The socket of a worker thread is created when the host may not accept connections yet (e.g. a named pipe instance is being created), so connecting is retried until the startup timeout
            function connectWorker() {
                const retryableErrors = new Set(["ENOENT", "EBUSY", "EAGAIN", "ECONNREFUSED"]);
                return new Promise((resolve, reject) => {
                    const attempt = () => {
                        const connection = net.connect(endpoint);
                        const onError = error => {
                            connection.destroy();
                            if (retryableErrors.has(error.code) && Date.now() < config.connectDeadline) {
                                setTimeout(attempt, 10);
                            } else {
                                reject(error);
                            }
                        };

                        connection.once("error", onError);
                        connection.once("connect", () => {
                            connection.off("error", onError);
                            parentPort.postMessage("connected");
                            resolve(connection);
                        });
                    };

                    attempt();
                });
            }

            function stringify(value, replacer) {
                const json = JSON.stringify(value, replacer);
                return json !== undefined && json.includes("\\ud") ? json.replace(loneSurrogateEscapePattern, "$1�") : json;
            }

            // Never throws: an error thrown by a handler of uncaught errors stops the process. console.error can throw, as it runs the custom inspection function of the error,
            // and as the code of a call can replace it.
            function logError(message, error) {
                try {
                    console.error(message, error);
                } catch {
                    try {
                        process.stderr.write(`${message} The error cannot be displayed\n`);
                    } catch {
                        // The error cannot be reported
                    }
                }
            }

            function send(message) {
                writeMessage([stringify(message) + "\n"]);
            }

            // Writes a message in several parts, so a large value is not copied into a new string. Messages are always written in the order of the calls to this function.
            function writeMessage(parts) {
                if (waitingMessages.length > 0 || !canWriteParts(parts)) {
                    waitingMessages.push(parts);
                    return;
                }

                writeParts(parts);
            }

            function canWriteParts(parts) {
                return socket.writableLength === 0 || parts.reduce((length, part) => length + part.length, socket.writableLength) <= MaxBufferedLength;
            }

            function writeParts(parts) {
                socket.cork();
                try {
                    for (let i = 0; i < parts.length - 1; i++) {
                        socket.write(parts[i]);
                    }

                    socket.write(parts[parts.length - 1], onMessageWritten);
                } finally {
                    socket.uncork();
                }
            }

            // Messages only wait while another message is being written, so there is always a write whose completion sends them
            function onMessageWritten(error) {
                if (error || waitingMessages.length === 0) {
                    return;
                }

                let count = 0;
                while (count < waitingMessages.length && canWriteParts(waitingMessages[count])) {
                    writeParts(waitingMessages[count]);
                    count++;
                }

                waitingMessages = waitingMessages.slice(count);
            }

            function toBase64(bytes) {
                return Buffer.from(bytes.buffer, bytes.byteOffset, bytes.byteLength).toString("base64");
            }

            function mapToObject(map) {
                // A null prototype, so a "__proto__" key is an own property
                const result = Object.create(null);
                for (const [key, value] of map) {
                    let name;
                    switch (typeof key) {
                        case "string":
                            name = key;
                            break;
                        case "number":
                        case "bigint":
                        case "boolean":
                            name = String(key);
                            break;
                        default:
                            throw new TypeError(`Cannot serialize a Map with a key of type '${key === null ? "null" : typeof key}'. Only string, number, bigint, and boolean keys are supported.`);
                    }

                    if (Object.hasOwn(result, name)) {
                        throw new TypeError(`Cannot serialize a Map with several keys converted to '${name}'`);
                    }

                    result[name] = value;
                }

                return result;
            }

            // Converts values that JSON.stringify cannot represent, or represents in a lossy way
            function resultReplacer(key, value) {
                switch (typeof value) {
                    case "number":
                        if (Number.isFinite(value)) {
                            return value === 0 && canWriteRawJson && Object.is(value, -0) ? JSON.rawJSON("-0") : value;
                        }

                        // Same representation as JsonNumberHandling.AllowNamedFloatingPointLiterals
                        return Number.isNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity";

                    case "bigint":
                        // Without JSON.rawJSON (Node.js 20 or earlier), JSON.stringify throws as BigInt values are not serializable
                        return canWriteRawJson ? JSON.rawJSON(value.toString()) : value;

                    case "object":
                        if (value === null || Array.isArray(value)) {
                            return value;
                        }

                        if (value instanceof Map) {
                            return mapToObject(value);
                        }

                        if (value instanceof Set) {
                            return Array.from(value);
                        }

                        if (value instanceof ArrayBuffer || (typeof SharedArrayBuffer === "function" && value instanceof SharedArrayBuffer)) {
                            return toBase64(new Uint8Array(value));
                        }

                        if (ArrayBuffer.isView(value)) {
                            // Bytes are sent as base64, as System.Text.Json does for byte[]. Other typed arrays are sent as arrays of numbers.
                            return value instanceof Uint8Array || value instanceof Uint8ClampedArray || value instanceof DataView ? toBase64(value) : Array.from(value);
                        }

                        // Buffer.prototype.toJSON converts the buffer to { type: "Buffer", data: [...] } before the replacer is called.
                        // The property is read without invoking getters, and the original value is only read for this shape, as reading it again may have side effects.
                        if (Object.getOwnPropertyDescriptor(value, "type")?.value === "Buffer") {
                            const original = this[key];
                            if (original instanceof Uint8Array) {
                                return toBase64(original);
                            }
                        }

                        return value;
                }

                return value;
            }

            function sendResult(id, result) {
                const json = stringify(result === undefined ? null : result, resultReplacer);
                if (json === undefined) {
                    // JSON.stringify omits the value, so the response would look like the response of a void call
                    const description = typeof result === "function" || typeof result === "symbol" ? `a ${typeof result}` : "a value whose JSON representation is undefined";
                    throw new TypeError(`The result is ${description}, which cannot be serialized as JSON. Use a call that returns a JSReference to keep it in the Node.js process, or a void call to ignore it.`);
                }

                writeMessage([`{"id":${id},"result":`, json, "}\n"]);
            }

            // Bounds the chain of causes, which can be cyclic
            const MaxErrorCauseDepth = 8;

            // Bounds each text of an error, so an error and its causes can be serialized: a character can be escaped to 6 characters, and a string is limited to about 512 million characters
            const MaxErrorTextLength = 1_000_000;

            // The end of a stack is kept when it is truncated, as it lists the functions after the message
            const TruncatedStackEndLength = 10_000;

            function truncateErrorText(text, endLength = 0) {
                if (text.length <= MaxErrorTextLength) {
                    return text;
                }

                return `${text.slice(0, MaxErrorTextLength - endLength)}... (truncated)${endLength === 0 ? "" : "\n" + text.slice(-endLength)}`;
            }

            // Never throws, as an error thrown while reporting an error would leave the call without a response
            function describeError(error, depth = 0) {
                try {
                    if (error instanceof Error) {
                        const description = {
                            name: truncateErrorText(String(error.name)),
                            message: truncateErrorText(String(error.message)),
                            stack: typeof error.stack === "string" ? truncateErrorText(error.stack, TruncatedStackEndLength) : null,
                        };

                        // e.g. "ENOENT" for the errors of node:fs
                        const code = error.code;
                        if (typeof code === "string" || typeof code === "number") {
                            description.code = truncateErrorText(String(code));
                        }

                        const cause = error.cause;
                        if (cause !== undefined && depth < MaxErrorCauseDepth) {
                            description.cause = describeError(cause, depth + 1);
                        }

                        return description;
                    }

                    return { name: typeof error, message: truncateErrorText(describeThrownValue(error)), stack: null };
                } catch {
                    return { name: typeof error, message: "The error cannot be converted to a string", stack: null };
                }
            }

            // An object thrown as an error (e.g. { code: "E_INVALID" }) is described by its JSON representation, which is more useful than "[object Object]"
            function describeThrownValue(value) {
                if (typeof value === "object" && value !== null) {
                    try {
                        const json = JSON.stringify(value, resultReplacer);
                        if (json !== undefined) {
                            return json;
                        }
                    } catch {
                        // e.g. a cyclic object
                    }
                }

                return String(value);
            }

            // The call would never complete without a response, so an error that cannot be serialized is replaced
            function sendError(id, error) {
                let json;
                try {
                    json = stringify({ id, error: describeError(error) });
                } catch {
                    // Replaced below
                }

                // It is undefined when the code of a call adds a toJSON method to the prototype of the objects
                writeMessage([json ?? `{"id":${id},"error":{"name":"Error","message":"The error cannot be serialized","stack":null}}`, "\n"]);
            }

            function toSpecifier(module) {
                if (path.isAbsolute(module)) {
                    return pathToFileURL(module).href;
                }

                // Only file and built-in module URLs are supported. Other schemes, such as data:, would run the code contained in the specifier.
                let url;
                try {
                    url = new URL(module);
                } catch {
                    // Not a URL: a relative path or a package name
                    return module;
                }

                if (url.protocol !== "file:" && url.protocol !== "node:") {
                    throw new Error(`The module '${module}' uses the unsupported URL scheme '${url.protocol}'. Only file: and node: URLs are supported.`);
                }

                return module;
            }

            // Inherited "constructor" and "__proto__" members give access to the Function constructor and to prototypes, so only own members with these names are accessible
            function hasMember(target, member) {
                if (member === "constructor" || member === "__proto__") {
                    return Object.hasOwn(target, member);
                }

                return member in target;
            }

            function callFunction(fn, thisArg, args) {
                if (codeCompilingFunctions.has(fn)) {
                    throw new TypeError("Functions that compile code, such as the Function constructor or eval, cannot be called");
                }

                return fn.apply(thisArg, args);
            }

            // Checks whether a value can be used with "new" without calling it. Arrow functions and methods are functions that are not constructors.
            function isConstructor(value) {
                if (typeof value !== "function") {
                    return false;
                }

                try {
                    Reflect.construct(Object, [], value);
                    return true;
                } catch {
                    return false;
                }
            }

            function constructInstance(constructor, args, description) {
                if (!isConstructor(constructor)) {
                    throw new TypeError(`${description} is not a constructor`);
                }

                if (codeCompilingFunctions.has(constructor)) {
                    throw new TypeError("Functions that compile code, such as the Function constructor or eval, cannot be called");
                }

                return Reflect.construct(constructor, args);
            }

            function getReference(id) {
                if (!references.has(id)) {
                    throw new Error(`The reference ${id} does not exist or was released`);
                }

                return references.get(id);
            }

            // Calls a .NET callback. The arguments are converted as the results of calls are.
            function invokeCallback(callback, args) {
                const json = stringify(args, resultReplacer);
                if (json === undefined) {
                    throw new TypeError("The arguments cannot be serialized as JSON");
                }

                const call = ++nextCallbackCallId;
                return new Promise((resolve, reject) => {
                    pendingCallbackCalls.set(call, { resolve, reject });
                    writeMessage([`{"type":"callback","call":${call},"callback":${callback},"args":`, json, "}\n"]);
                });
            }

            function createCallbackFunction(callback) {
                const fn = async (...args) => await invokeCallback(callback, args);
                callbackRegistry.register(fn, callback);
                return fn;
            }

            function completeCallbackCall(message, error) {
                const pending = pendingCallbackCalls.get(message.call);
                if (pending === undefined) {
                    return;
                }

                pendingCallbackCalls.delete(message.call);
                if (error !== undefined) {
                    pending.reject(error);
                    return;
                }

                if (message.error !== undefined && message.error !== null) {
                    const dotnetError = new Error(String(message.error.message));
                    dotnetError.name = String(message.error.name);
                    pending.reject(dotnetError);
                    return;
                }

                try {
                    pending.resolve(decodeArguments(message)[0]);
                } catch (decodeError) {
                    pending.reject(decodeError);
                }
            }

            function decodeValue(entry, callbacks) {
                switch (entry.type) {
                    case "undefined":
                        return undefined;
                    case "bigint":
                        return BigInt(entry.value);
                    case "number":
                        return Number(entry.value);
                    case "date":
                        return new Date(entry.value);
                    case "uint8Array":
                        // Copy the data, so the Uint8Array does not expose the shared memory pool of Buffer
                        return new Uint8Array(Buffer.from(entry.value, "base64"));
                    case "reference":
                        return getReference(entry.value);
                    case "callback": {
                        // The same callback is the same function in a message
                        let fn = callbacks.get(entry.value);
                        if (fn === undefined) {
                            fn = createCallbackFunction(entry.value);
                            callbacks.set(entry.value, fn);
                        }

                        return fn;
                    }
                    default:
                        throw new Error(`Unknown value type '${entry.type}'`);
                }
            }

            // Values that JSON cannot represent are sent as null, with their location in the arguments
            function decodeArguments(message) {
                const args = message.args ?? [];
                const callbacks = new Map();
                for (const entry of message.values ?? []) {
                    const path = entry.path;
                    let container = args;
                    for (let i = 0; i < path.length - 1; i++) {
                        container = container[path[i]];
                    }

                    // Containers are created by JSON.parse, so even keys such as "__proto__" are own properties
                    container[path[path.length - 1]] = decodeValue(entry, callbacks);
                }

                return args;
            }

            async function invoke(message, args) {
                const module = await importModule(toSpecifier(message.module));

                // Functions are called with their container as "this", so methods of exported objects work (e.g. CommonJS "module.exports = { method() { return this... } }")
                const hasObjectDefault = module.default !== null && (typeof module.default === "object" || typeof module.default === "function");
                let container;
                let target;
                if (message.export === null || message.export === undefined) {
                    target = module.default;
                } else if (message.export in module) {
                    target = module[message.export];

                    // Named exports detected in a CommonJS module are copies of the properties of module.exports, which is the expected "this"
                    container = hasObjectDefault && module.default[message.export] === target ? module.default : module;
                } else if (hasObjectDefault && hasMember(module.default, message.export)) {
                    container = module.default;
                    target = module.default[message.export];
                } else {
                    throw new Error(`The module '${message.module}' does not export '${message.export}'`);
                }

                if (message.construct === true) {
                    return constructInstance(target, args, message.export === null || message.export === undefined ? `The default export of the module '${message.module}'` : `The export '${message.export}' of the module '${message.module}'`);
                }

                if (typeof target === "function") {
                    return await callFunction(target, container, args);
                }

                return target;
            }

            async function invokeMember(target, member, args, construct) {
                if (construct && (member === null || member === undefined)) {
                    return constructInstance(target, args, "The referenced value");
                }

                if (member === null || member === undefined) {
                    if (typeof target !== "function") {
                        throw new TypeError("The referenced value is not a function");
                    }

                    return await callFunction(target, undefined, args);
                }

                if (target === null || target === undefined || !hasMember(Object(target), member)) {
                    throw new Error(`The referenced value does not have a member '${member}'`);
                }

                const value = target[member];
                if (construct) {
                    return constructInstance(value, args, `The member '${member}' of the referenced value`);
                }

                if (typeof value === "function") {
                    return await callFunction(value, target, args);
                }

                return value;
            }

            async function evaluate(message, args) {
                // "args" is only declared when the caller provides arguments, so code declaring its own "args" variable still compiles
                if (args === undefined) {
                    return await new AsyncFunction("require", message.code)(requireOutsideOfCall);
                }

                return await new AsyncFunction("require", "args", message.code)(requireOutsideOfCall, args);
            }

            // Resources that run their callback once (promises, timeouts, I/O requests...) belong to the call that creates them, as well as the one-shot compressions (e.g. zlib.gzip),
            // and the instances of AsyncResource, whose purpose is to run code on behalf of the code that creates them (e.g. AsyncResource.bind).
            // Long-lived resources (intervals, sockets, servers, workers, event emitters, compression streams...) can run code for other calls, e.g. a connection pool created by the first call that needs it,
            // so the code they run does not belong to a call: it would make the host kill the process for a call that is not canceled.
            const oneShotResourceTypePattern = /^(?:PROMISE|Microtask|TickObject|Immediate)$|REQ|CONNECTWRAP|WRITEWRAP|SHUTDOWNWRAP|SENDWRAP|QUERYWRAP/;
            const oneShotResourceTypes = new Map();

            function isOneShotResource(type, resource) {
                if (type === "Timeout") {
                    // _repeat is set when the timeout is created by setInterval
                    return !resource._repeat;
                }

                let result = oneShotResourceTypes.get(type);
                if (result === undefined) {
                    result = oneShotResourceTypePattern.test(type);
                    oneShotResourceTypes.set(type, result);
                }

                // EventEmitterAsyncResource creates a resource with this property
                return result || (resource instanceof AsyncResource && !("eventEmitter" in resource));
            }

            // The functions of node:zlib that take a callback (e.g. zlib.gzip) create a stream that has this callback. It is not known yet when the resource is created.
            function isOneShotCompression(resource) {
                const ownerSymbol = Object.getOwnPropertySymbols(resource).find(symbol => symbol.description === "owner_symbol");
                return ownerSymbol !== undefined && typeof resource[ownerSymbol]?.cb === "function";
            }

            // Microtasks (promise reactions, queueMicrotask, process.nextTick) run between the callbacks of the event loop, so they are part of the same turn of the event loop
            function isMacrotask(resource) {
                return !(resource instanceof Promise) && resource?.[microtaskSymbol] !== true;
            }

            // Returns the time in milliseconds, with the same origin on all the threads of the process: the origin of performance.now() depends on the thread, and process.hrtime(), which is slower, uses the same clock.
            // The watchdog thread evaluates its source code, so it must not use anything declared outside of it.
            function createClock() {
                // The code of a call can replace the function (e.g. fake timers)
                const now = performance.now.bind(performance);
                let offset = 0;
                let precision = Infinity;

                // The thread can be suspended between the two clocks, so the most precise measure is used
                for (let i = 0; i < 5; i++) {
                    const before = now();
                    const [seconds, nanoseconds] = process.hrtime();
                    const after = now();
                    if (after - before < precision) {
                        precision = after - before;
                        offset = seconds * 1000 + nanoseconds / 1_000_000 - after;
                    }
                }

                return () => now() + offset;
            }

            // Reads the call that runs on a thread, and for how long it has been running in the current turn of its event loop, from the state shared with the thread (see startTracking).
            // The watchdog thread evaluates its source code, with createClock, so it must not use anything else declared outside of it.
            function createCallObserver(state) {
                const runningCall = new BigInt64Array(state, 0, 1);
                const version = new Int32Array(state, 8, 1);
                const startTime = new Int32Array(state, 12, 1);
                const otherCall = new BigInt64Array(state, 16, 1);
                const clock = createClock();
                return () => {
                    for (let i = 0; i < 100; i++) {
                        // The clock is read first, so the call is not charged for the time this thread is suspended
                        const now = Math.floor(clock()) | 0;
                        const currentVersion = Atomics.load(version, 0);
                        const running = Atomics.load(runningCall, 0);
                        const other = Atomics.load(otherCall, 0);
                        const start = Atomics.load(startTime, 0);
                        if ((currentVersion & 1) === 0 && Atomics.load(version, 0) === currentVersion) {
                            // Only the identifier of the running call changes when the event loop becomes idle
                            return { running, other: running === 0n ? 0n : other, elapsed: Math.max(0, (now - start) | 0) };
                        }
                    }

                    // The running call changes all the time. The host asks again later.
                    return { running: 0n, other: 0n, elapsed: 0 };
                };
            }

            // Runs on a worker thread, so it answers the host even when the event loop of the main thread is blocked.
            // The host asks it which call runs on the main thread, and for how long it has been running in the current turn of the event loop,
            // so it can kill the process only when a canceled call blocks the event loop (NodeJsHostOptions.UnresponsiveTimeout).
            // Its source code is evaluated by the worker, with createClock and createCallObserver, so it only uses dynamic imports, which work whatever the module type of the worker.
            async function watchdog() {
                const { workerData } = await import("node:worker_threads");
                const { default: net } = await import("node:net");
                const observe = createCallObserver(workerData.state);
                const socket = net.connect(workerData.endpoint);
                socket.setEncoding("utf8");
                socket.on("error", () => socket.destroy());
                socket.write(JSON.stringify({ type: "hello", token: workerData.token }) + "\n");

                // Each line is a request for the running call
                let incompleteLine = "";
                socket.on("data", chunk => {
                    incompleteLine += chunk;
                    let index;
                    while ((index = incompleteLine.indexOf("\n")) >= 0) {
                        incompleteLine = incompleteLine.slice(index + 1);
                        const { running, other, elapsed } = observe();
                        socket.write(`{"running":${running},"other":${other},"elapsed":${elapsed}}\n`);
                    }
                });
            }

            // Code that belongs to a call, or to two calls: the host stops it only when none of them is waiting for its result.
            // turn: the last turn of the event loop that ran the code, time: for how long this turn ran it, in milliseconds
            function createTrackedCall(id, otherId = 0n) {
                return { id, otherId, calls: undefined, completed: false, jointCalls: undefined, turn: 0, time: 0 };
            }

            // Gets the code that belongs to the calls of two codes. It is the same object each time, as it measures the time of the code.
            function joinCalls(first, second) {
                const calls = [];
                for (const code of [first, second]) {
                    for (const call of code.calls ?? [code]) {
                        if (!call.completed && !calls.includes(call)) {
                            calls.push(call);
                        }
                    }
                }

                if (calls.length < 2) {
                    return calls[0] ?? second;
                }

                if (calls.length > 2) {
                    return sharedCode;
                }

                const [call, otherCall] = calls[0].id < calls[1].id ? calls : [calls[1], calls[0]];
                call.jointCalls ??= new WeakMap();
                let result = call.jointCalls.get(otherCall);
                if (result === undefined) {
                    result = createTrackedCall(call.id, otherCall.id);
                    result.calls = [call, otherCall];
                    call.jointCalls.set(otherCall, result);
                }

                return result;
            }

            function createTrackingState() {
                return new SharedArrayBuffer(24);
            }

            // Tracks the call whose code runs on the current thread, and for how long each call runs in the current turn of its event loop, in the state shared with the thread that answers the host.
            // The state contains the identifiers of the running call and of the other call its code belongs to (0 when there is none), a version that is odd while the state changes,
            // and the time when the call would have started if it had run without interruption.
            // The time is measured per call, so a call is not charged for the time of the other calls of the same turn, nor for the time the event loop is idle.
            function startTracking(state) {
                const runningCall = new BigInt64Array(state, 0, 1);
                const version = new Int32Array(state, 8, 1);
                const startTime = new Int32Array(state, 12, 1);
                const otherCall = new BigInt64Array(state, 16, 1);
                const clock = createClock();
                const stack = [];
                let current = idleCall;
                let turn = 0;

                // The call whose time is being measured. Reading the clock is slow compared to a microtask, so the measure continues between two microtasks of the same call.
                let measuredCall = idleCall;
                let measuredSince = 0;

                // The last turn that ran microtasks. An immediate ends it before the event loop is idle, as a microtask that is not started by a macrotask
                // (e.g. after Atomics.waitAsync) does not start a new turn.
                let turnWithMicrotasks = -1;
                let creatingImmediate = false;

                const getTurnTime = call => {
                    if (call.turn !== turn) {
                        call.turn = turn;
                        call.time = 0;
                    }

                    return call.time;
                };

                const startTurn = () => {
                    turn = (turn + 1) | 0;
                    measuredCall = idleCall;
                };

                const measure = call => {
                    const now = clock();
                    if (measuredCall !== idleCall) {
                        measuredCall.time = getTurnTime(measuredCall) + now - measuredSince;
                    }

                    measuredCall = call;
                    measuredSince = now;
                    Atomics.add(version, 0, 1);
                    Atomics.store(startTime, 0, Math.ceil(now - getTurnTime(call)) | 0);
                    Atomics.store(runningCall, 0, call.id);
                    Atomics.store(otherCall, 0, call.otherId);
                    Atomics.add(version, 0, 1);
                };

                const endTurnBeforeIdle = () => {
                    turnWithMicrotasks = turn;
                    creatingImmediate = true;
                    setImmediate(() => { });
                    creatingImmediate = false;
                };

                const getRunningCall = resource => {
                    let call = resource?.[callSymbol];
                    if (call === undefined && resource?.[compressionCallSymbol] !== undefined && isOneShotCompression(resource)) {
                        call = resource[compressionCallSymbol];
                    }

                    if (call === undefined) {
                        // A resource that belongs to no call, but whose code is run synchronously by a call (e.g. AsyncResource.runInAsyncScope), runs code of this call
                        return current === idleCall ? unattributedCode : current;
                    }

                    if (call === current || call === unattributedCode || current === idleCall || current === unattributedCode) {
                        return call;
                    }

                    if (current === sharedCode) {
                        return sharedCode;
                    }

                    // A call runs code synchronously with the resource of another one. It can be code of the running call (e.g. a function returned by AsyncLocalStorage.snapshot()
                    // that all the calls use), or code of the call that created the resource (e.g. AsyncResource.bind).
                    return joinCalls(current, call);
                };

                // Asynchronous operations (promises, timeouts, I/O...) belong to the call that started them, so the code they run is attributed to it.
                // An exception thrown by a hook stops the process, so the hooks never throw.
                createHook({
                    init(asyncId, type, triggerAsyncId, resource) {
                        if (creatingImmediate) {
                            return;
                        }

                        try {
                            if (type === "TickObject" || type === "Microtask") {
                                resource[microtaskSymbol] = true;
                            }

                            if (current !== idleCall && current !== unattributedCode && current !== sharedCode) {
                                if (isOneShotResource(type, resource)) {
                                    resource[callSymbol] = current;
                                } else if (type === "ZLIB") {
                                    resource[compressionCallSymbol] = current;
                                }
                            }
                        } catch {
                            // The resource is not extensible
                        }
                    },
                    before() {
                        const resource = executionAsyncResource();
                        const call = getRunningCall(resource);
                        if (stack.length === 0) {
                            if (isMacrotask(resource)) {
                                startTurn();
                            } else if (turnWithMicrotasks !== turn) {
                                endTurnBeforeIdle();
                            }
                        }

                        stack.push(current);
                        if (call !== measuredCall) {
                            measure(call);
                        } else if (call !== current) {
                            Atomics.store(runningCall, 0, call.id);
                        }

                        current = call;
                    },
                    after() {
                        current = stack.pop() ?? idleCall;
                        if (current === idleCall && turnWithMicrotasks === turn) {
                            Atomics.store(runningCall, 0, idleCall.id);
                        } else if (current !== measuredCall) {
                            measure(current);
                        }
                    },
                }).enable();
                tracking = true;
            }

            function startWatchdog() {
                const state = createTrackingState();
                startTracking(state);

                const code = `const createClock = ${createClock};\nconst createCallObserver = ${createCallObserver};\n(${watchdog})();`;
                const worker = new Worker(code, { eval: true, workerData: { endpoint, token, state } });
                worker.unref();
                worker.on("error", error => {
                    logError("The watchdog failed:", error);
                    socket.destroy();
                });
            }

            // Starts the worker threads that run the calls (NodeJsHostOptions.WorkerThreads). Each one connects to the host, which sends it calls directly.
            // A worker thread that exits (e.g. process.exit() or terminated by the host) is restarted, and the host is notified, so it fails the calls of the worker thread.
            function startWorkers(message) {
                // The endpoint and the token are removed from workerData before running the calls, so the code of the calls cannot read them
                const code = `(async () => {
                    const workerThreads = await import("node:worker_threads");
                    const config = { ...workerThreads.workerData };
                    delete workerThreads.workerData.endpoint;
                    delete workerThreads.workerData.token;
                    await (${startRuntime})(config);
                })();`;

                const connectTimeout = typeof message.connectTimeout === "number" ? message.connectTimeout : Infinity;
                const spawn = (index, generation) => {
                    const state = message.tracking ? createTrackingState() : undefined;
                    const slot = { generation, connected: false, observe: state === undefined ? undefined : createCallObserver(state) };
                    slot.worker = new Worker(code, { eval: true, workerData: { endpoint, token, worker: index, generation, state, connectDeadline: Date.now() + connectTimeout } });
                    slot.worker.on("message", () => slot.connected = true);
                    slot.worker.on("error", error => logError(`The worker thread ${index} failed:`, error));
                    slot.worker.on("exit", exitCode => {
                        send({ type: "workerExit", worker: index, generation, exitCode });

                        // Restarting a worker thread that cannot start would never end, so the process exits instead
                        if (!slot.connected) {
                            logError(`The worker thread ${index} failed:`, "it exited before connecting to the host");
                            socket.destroy();
                            return;
                        }

                        try {
                            spawn(index, generation + 1);
                        } catch (error) {
                            // e.g. the limit of threads of the process is reached. The calls would wait forever for the worker thread, so the process exits instead.
                            logError(`The worker thread ${index} cannot be restarted:`, error);
                            socket.destroy();
                        }
                    });
                    workerSlots[index] = slot;
                };

                for (let i = 0; i < message.count; i++) {
                    spawn(i, 1);
                }
            }

            function getRunningCalls() {
                const result = [];
                workerSlots.forEach((slot, worker) => {
                    if (slot.observe !== undefined) {
                        const { running, other, elapsed } = slot.observe();

                        // Identifiers of calls are smaller than Number.MAX_SAFE_INTEGER, and a BigInt cannot be serialized before Node.js 21
                        result.push({ worker, generation: slot.generation, running: Number(running), other: Number(other), elapsed });
                    }
                });

                return result;
            }

            // Module initialization (the top-level code of a module, and the timers and connections it creates) is shared by all the calls,
            // so it does not belong to the call that happens to load the module first, and does not see its AbortSignal
            function runOutsideOfCall(fn, ...args) {
                if (!tracking) {
                    return callSignal.run(undefined, fn, ...args);
                }

                // The resource is created by a call, so it is explicitly excluded
                const resource = new AsyncResource("MeziantouNodeJsModuleLoading");
                resource[callSymbol] = unattributedCode;
                return resource.runInAsyncScope(() => callSignal.run(undefined, fn, ...args));
            }

            function importModule(specifier) {
                return runOutsideOfCall(() => import(specifier));
            }

            // The require function passed to evaluated code. Its properties (resolve, cache...) are the ones of the actual require function.
            const requireOutsideOfCall = Object.assign(function require(id) { return runOutsideOfCall(nodeRequire, id); }, nodeRequire);

            // Runs the code of a call with its AbortSignal, and in its own asynchronous context once the tracking is started, so the code it runs is attributed to it
            function run(message) {
                const id = message.id;
                if (typeof id !== "number") {
                    handle(message);
                    return;
                }

                const controller = new AbortController();
                let runInCall = (fn, ...args) => callSignal.run(controller.signal, fn, ...args);
                let trackedCall;
                if (tracking) {
                    const resource = new AsyncResource("MeziantouNodeJsCall");
                    trackedCall = createTrackedCall(BigInt(id));
                    resource[callSymbol] = trackedCall;
                    const runWithSignal = runInCall;
                    runInCall = (fn, ...args) => resource.runInAsyncScope(runWithSignal, undefined, fn, ...args);
                }

                // The abort listeners are code of the call
                abortCallbacks.set(id, () => runInCall(() => controller.abort()));
                const complete = () => {
                    abortCallbacks.delete(id);
                    if (trackedCall !== undefined) {
                        trackedCall.completed = true;
                    }
                };
                runInCall(handle, message).then(complete, complete);
            }

            // The host cancels a call. A call that already completed is ignored.
            function cancel(id) {
                const abort = abortCallbacks.get(id);
                if (abort === undefined) {
                    return;
                }

                abortCallbacks.delete(id);
                try {
                    abort();
                } catch (error) {
                    // An abort listener threw
                    logError("Uncaught exception:", error);
                }
            }

            async function handle(message) {
                switch (message.type) {
                    case "release":
                        references.delete(message.reference);
                        return;

                    case "callbackResult":
                        completeCallbackCall(message);
                        return;

                    case "cancel":
                        cancel(message.call);
                        return;

                    case "watchdog":
                        try {
                            startWatchdog();
                        } catch (error) {
                            // The host waits for the watchdog to connect, so stop the process instead
                            logError("Cannot start the watchdog:", error);
                            socket.destroy();
                        }

                        return;

                    case "workers":
                        try {
                            startWorkers(message);
                        } catch (error) {
                            // The host waits for the worker threads to connect, so stop the process instead
                            logError("Cannot start the worker threads:", error);
                            socket.destroy();
                        }

                        return;

                    case "terminateWorker": {
                        // The worker thread is restarted once it exits
                        const slot = workerSlots[message.worker];
                        if (slot?.generation === message.generation) {
                            slot.worker.terminate();
                        }

                        return;
                    }
                }

                try {
                    // Arguments and targets are resolved before awaiting anything, so a reference released by a later message is still available to this call
                    let result;
                    switch (message.type) {
                        case "invoke":
                            result = invoke(message, decodeArguments(message));
                            break;
                        case "invokeReference":
                            result = invokeMember(getReference(message.reference), message.member, decodeArguments(message), message.construct === true);
                            break;
                        case "getReference":
                            result = getReference(message.reference);
                            break;
                        case "eval":
                            result = evaluate(message, message.args === undefined ? undefined : decodeArguments(message));
                            break;
                        case "debug":
                            result = { references: references.size };
                            break;
                        case "running":
                            result = getRunningCalls();
                            break;
                        default:
                            throw new Error(`Unknown message type '${message.type}'`);
                    }

                    result = await result;
                    switch (message.returns) {
                        case "void":
                            send({ id: message.id });
                            break;
                        case "reference": {
                            const reference = ++nextReferenceId;
                            references.set(reference, result);
                            send({ id: message.id, reference });
                            break;
                        }
                        default:
                            sendResult(message.id, result);
                            break;
                    }
                } catch (error) {
                    sendError(message.id, error);
                }
            }

            // Requests always start with their identifier, so a request that cannot be parsed can still be answered.
            // The result of a .NET callback starts with the identifier of its call, so the call can still be rejected.
            const requestIdPattern = /^\{"id":(\d+)[,}]/;
            const callbackResultPattern = /^\{"type":"callbackResult","call":(\d+)[,}]/;

            function processLine(parts) {
                let message;
                try {
                    const line = parts.length === 1 ? parts[0] : parts.join("");
                    if (line.length === 0) {
                        return;
                    }

                    message = JSON.parse(line);
                } catch (error) {
                    // e.g. the message exceeds the maximum length of a string
                    let prefix = "";
                    for (const part of parts) {
                        prefix += part.slice(0, 64);
                        if (prefix.length >= 64) {
                            break;
                        }
                    }

                    const reportedError = error instanceof RangeError ? new RangeError(`The message is too large to be processed by Node.js: ${error.message}`) : error;
                    const callbackMatch = callbackResultPattern.exec(prefix);
                    if (callbackMatch !== null) {
                        completeCallbackCall({ call: Number(callbackMatch[1]) }, reportedError);
                        return;
                    }

                    const match = requestIdPattern.exec(prefix);
                    if (match === null) {
                        // Nothing can be answered, so stop the process instead of leaving calls pending forever
                        logError("Invalid message:", error);
                        socket.destroy();
                        return;
                    }

                    sendError(Number(match[1]), reportedError);
                    return;
                }

                run(message);
            }

            // Each call runs on a worker thread, so the asynchronous context of the calls is tracked by the worker threads
            if (isWorker && config.state !== undefined) {
                startTracking(config.state);
            }

            socket = isWorker ? await connectWorker() : net.connect(endpoint);
            socket.setEncoding("utf8");
            socket.on("error", error => {
                // The .NET process closes the connection to stop the thread, which is not an error. On Windows, writing to a closed named pipe fails with EOF.
                if (error.code !== "EPIPE" && error.code !== "ECONNRESET" && error.code !== "EOF") {
                    try {
                        // console.error is asynchronous on a worker thread, so the message would be lost
                        fs.writeSync(2, `The connection with the .NET process failed: ${error.stack}\n`);
                    } catch {
                        // The error cannot be reported
                    }
                }

                process.exit(1);
            });

            // On a worker thread, it only stops the worker thread
            socket.on("close", () => process.exit(0));

            // Only the new chunk is searched for line breaks, and the parts of an incomplete line are joined once complete,
            // so a large message split into many chunks is processed in linear time
            let incompleteLine = [];
            socket.on("data", chunk => {
                let start = 0;
                let index;
                while ((index = chunk.indexOf("\n", start)) >= 0) {
                    incompleteLine.push(chunk.slice(start, index));
                    start = index + 1;

                    // The parts are detached before being processed, so a line that cannot be processed does not corrupt the following ones
                    const parts = incompleteLine;
                    incompleteLine = [];
                    processLine(parts);
                }

                if (start < chunk.length) {
                    incompleteLine.push(chunk.slice(start));
                }
            });

            if (isWorker) {
                send({ type: "hello", token, worker: config.worker, generation: config.generation });
            } else {
                send({ type: "hello", token, version: process.version });
            }
        }

        """u8;
}
