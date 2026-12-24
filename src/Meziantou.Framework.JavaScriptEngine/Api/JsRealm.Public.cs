using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

// The objects created by the host in a realm.
public sealed partial class JsRealm
{
    /// <summary>Gets %Object.prototype% of the realm.</summary>
    public JsObject ObjectPrototype => Intrinsics.ObjectPrototype;

    /// <summary>Gets %Function.prototype% of the realm.</summary>
    public JsObject FunctionPrototype => Intrinsics.FunctionPrototype;

    /// <summary>
    /// Gets %AbstractModuleSource% of the realm (https://tc39.es/proposal-source-phase-imports/#sec-abstractmodulesource-objects):
    /// the abstract class that the classes of the module source objects (e.g. <c>WebAssembly.Module</c>) extend. It is not a
    /// global. See <see cref="JsModule.ModuleSource"/>.
    /// </summary>
    public JsFunction AbstractModuleSource => Intrinsics.AbstractModuleSource;

    /// <summary>
    /// Gets a function that is not reachable from the scripts, called as <c>Promise.prototype.then</c>: the <c>this</c> value is
    /// the promise, and the arguments are <c>onFulfilled</c> and <c>onRejected</c>. It returns a new promise whose constructor is
    /// %Promise% of the realm: PerformPromiseThen(promise, onFulfilled, onRejected, NewPromiseCapability(%Promise%))
    /// (https://tc39.es/ecma262/#sec-performpromisethen).
    /// </summary>
    /// <remarks>
    /// <c>Promise.prototype.then</c> reads the <c>constructor</c> property of the promise, and a script can replace
    /// <c>Promise.prototype.constructor</c> to run its code there. A host whose own scripts run in the realm of other scripts uses
    /// this function for the promises that the other scripts must not see.
    /// </remarks>
    public JsFunction PerformPromiseThen => Intrinsics.PerformPromiseThen;

    /// <summary>Creates an ordinary object (OrdinaryObjectCreate(proto)).</summary>
    /// <param name="prototype">The prototype, or null for an object without prototype.</param>
    /// <exception cref="InvalidOperationException">The prototype belongs to another engine.</exception>
    public JsObject CreateObject(JsObject? prototype)
    {
        if (prototype is not null)
        {
            JsObject.CheckValueOwner(Engine, prototype);
        }

        return new JsObject(prototype);
    }

    /// <summary>Creates an ordinary object whose prototype is %Object.prototype%.</summary>
    public JsObject CreateObject() => new(Intrinsics.ObjectPrototype);

    /// <summary>Creates an array (CreateArrayFromList).</summary>
    /// <exception cref="InvalidOperationException">An item belongs to another engine.</exception>
    public JsArray CreateArray(ReadOnlySpan<JsValue> items)
    {
        foreach (var item in items)
        {
            JsObject.CheckValueOwner(Engine, item);
        }

        return JsArray.Create(this, items);
    }

    /// <summary>Creates a built-in function (CreateBuiltinFunction): its <c>name</c> and <c>length</c> are set; it is not a constructor.</summary>
    /// <remarks>
    /// The scripts get the values that <paramref name="function"/> returns and throws. An object of another engine is an error
    /// of the host: returning it throws an <see cref="InvalidOperationException"/>. When the function throws the
    /// <see cref="JsException"/> of another engine, the script gets an error of this realm with the same name and the same
    /// message, whose exception has the original one as its <see cref="Exception.InnerException"/>.
    /// </remarks>
    public JsFunction CreateFunction(string name, int length, JsNativeFunction function) => CreateFunction(name, length, function, runInCallerRealm: false);

    /// <summary>Creates a built-in function (CreateBuiltinFunction): its <c>name</c> and <c>length</c> are set; it is not a constructor.</summary>
    /// <param name="name">The name of the function.</param>
    /// <param name="length">The number of parameters of the function.</param>
    /// <param name="function">The implementation of the function.</param>
    /// <param name="runInCallerRealm">
    /// Whether the current realm while the function runs is the realm of its caller instead of the realm of the function
    /// (<see cref="JsEngine.CurrentRealm"/>, the realm of the objects created by the built-ins and the API): e.g. a function
    /// that implements an internal method of an exotic object (the traps of a proxy), which runs in the realm of the code
    /// that uses the object, or the functions of a host whose objects are created in the realm of the calling code.
    /// </param>
    public JsFunction CreateFunction(string name, int length, JsNativeFunction function, bool runInCallerRealm)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(function);
        var engine = Engine;
        var result = CreateBuiltinFunction(name, length, (_, thisValue, arguments, _) =>
        {
            JsValue value;
            JsException? foreignException = null;
            try
            {
                value = function(thisValue, arguments);
            }
            catch (JsTerminationException exception) when (engine.RecordTermination(exception))
            {
                throw;
            }
            catch (JsException exception) when (exception.HasForeignValue(engine))
            {
                // Thrown after the catch block, which runs on top of the stack of the exception
                foreignException = exception;
                value = default;
            }

            // The function may have caught the termination of a nested call: the script must not continue
            engine.ThrowIfTerminationPending();
            return CheckNativeResult(engine, value, foreignException);
        });
        result.RunsInCallerRealm = runInCallerRealm;
        return result;
    }

    /// <summary>Creates a built-in function that is a constructor; its <c>prototype</c> property is not defined.</summary>
    public JsFunction CreateConstructor(string name, int length, JsNativeConstructor constructor)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(constructor);
        var engine = Engine;
        return CreateBuiltinFunction(name, length, (_, thisValue, arguments, newTarget) =>
        {
            JsValue value;
            JsException? foreignException = null;
            try
            {
                value = constructor(thisValue, arguments, newTarget);
            }
            catch (JsTerminationException exception) when (engine.RecordTermination(exception))
            {
                throw;
            }
            catch (JsException exception) when (exception.HasForeignValue(engine))
            {
                foreignException = exception;
                value = default;
            }

            engine.ThrowIfTerminationPending();
            return CheckNativeResult(engine, value, foreignException);
        }, isConstructor: true);
    }

    /// <summary>
    /// Checks what a function of the host gives to the scripts: an object of another engine would give them access to this
    /// engine. A returned object is an error of the host; a thrown error (e.g. the error of a script that the function runs in
    /// another engine) becomes an error of the realm.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue CheckNativeResult(JsEngine engine, JsValue value, JsException? foreignException)
    {
        if (foreignException is not null)
            ThrowLocalException(foreignException);

        JsObject.CheckValueOwner(engine, value);
        return value;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowLocalException(JsException exception) => throw new JsException(CreateLocalError(exception.Value), Engine.GetCurrentLocation(), exception);

    /// <summary>
    /// Creates the error of the realm that replaces a value thrown by another engine: an error with the same name and the
    /// same message, read without running code.
    /// </summary>
    internal JsObject CreateLocalError(JsValue foreignValue)
    {
        var foreignObject = foreignValue.AsObject();
        var name = ErrorFormatting.GetDataPropertyString(foreignObject, "name");
        var message = ErrorFormatting.GetDataPropertyString(foreignObject, "message");
        if (name is null && message is null)
        {
            // Not an error object (e.g. throw {})
            message = ErrorFormatting.GetDescription(foreignValue);
        }

        // Another name (a class of the scripts, an AggregateError, which has a list of errors) is the name of an Error
        ErrorType? nativeType = name switch
        {
            null or "Error" => ErrorType.Error,
            "EvalError" => ErrorType.EvalError,
            "RangeError" => ErrorType.RangeError,
            "ReferenceError" => ErrorType.ReferenceError,
            "SyntaxError" => ErrorType.SyntaxError,
            "TypeError" => ErrorType.TypeError,
            "URIError" => ErrorType.URIError,
            _ => null,
        };
        var error = new JsErrorObject(Intrinsics.GetErrorPrototype(nativeType ?? ErrorType.Error));
        error.DefineBuiltIn("message", message ?? "");
        if (nativeType is null)
        {
            error.DefineBuiltIn("name", name!);
        }

        error.CaptureStackTrace(Engine);
        return error;
    }

    /// <summary>Creates a native error of the realm, with its stack trace.</summary>
    public JsObject CreateError(JsErrorType type, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var scope = Engine.Enter();
        return CreateError(ToErrorType(type), message);
    }

    /// <summary>Creates the exception that throws a new native error of the realm.</summary>
    public JsException CreateException(JsErrorType type, string message) => new(CreateError(type, message));

    /// <summary>Creates a Date object.</summary>
    /// <param name="timeValue">The time value: milliseconds since the Unix epoch, or NaN for an invalid date.</param>
    public JsObject CreateDate(double timeValue) => new JsDateObject(Intrinsics.DatePrototype, DateOperations.TimeClip(timeValue));

    /// <summary>Creates an ArrayBuffer containing a copy of <paramref name="bytes"/>.</summary>
    public JsObject CreateArrayBuffer(ReadOnlySpan<byte> bytes)
    {
        using var scope = Engine.Enter();
        var buffer = JsArrayBuffer.Create(this, bytes.Length);
        bytes.CopyTo(buffer.GetSpan());
        return buffer;
    }

    /// <summary>
    /// Creates an ArrayBuffer whose data block is <paramref name="memory"/> (the bytes are shared, not copied). When
    /// <paramref name="detachKey"/> is not undefined, the scripts cannot detach nor transfer the buffer (e.g. the buffer of a
    /// <c>WebAssembly.Memory</c>); <see cref="JsBinaryData.DetachArrayBuffer"/> detaches it with the key.
    /// </summary>
    public JsObject CreateArrayBuffer(Memory<byte> memory, JsValue detachKey) => JsArrayBuffer.CreateExternal(this, memory, detachKey);

    /// <summary>
    /// Creates a resizable ArrayBuffer whose data block is <paramref name="memory"/> (the bytes are shared, not copied), whose
    /// [[ArrayBufferMaxByteLength]] is <paramref name="maxByteLength"/>, and whose <c>resize()</c> calls
    /// <paramref name="resize"/> with the buffer and the new byte length (HostResizeArrayBuffer): the callback resizes the
    /// data (see <see cref="JsBinaryData.SetArrayBufferMemory"/>) or throws. The detach key is the one of
    /// <see cref="CreateArrayBuffer(Memory{byte}, JsValue)"/>.
    /// </summary>
    public JsObject CreateResizableArrayBuffer(Memory<byte> memory, int maxByteLength, JsValue detachKey, Action<JsObject, int> resize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxByteLength, memory.Length);
        ArgumentNullException.ThrowIfNull(resize);
        var buffer = JsArrayBuffer.CreateExternal(this, memory, detachKey, maxByteLength);
        buffer.HostResize = resize;
        return buffer;
    }

    /// <summary>Creates a SharedArrayBuffer whose data is a Shared Data Block (e.g. the block of a SharedArrayBuffer of another engine).</summary>
    public JsObject CreateSharedArrayBuffer(JsSharedDataBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return JsArrayBuffer.CreateShared(this, block);
    }

    /// <summary>
    /// Creates a fixed-length SharedArrayBuffer whose data is the first <paramref name="byteLength"/> bytes of a Shared Data
    /// Block: the buffer keeps its byte length when a growable block grows.
    /// </summary>
    public JsObject CreateSharedArrayBuffer(JsSharedDataBlock block, int byteLength)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentOutOfRangeException.ThrowIfNegative(byteLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(byteLength, block.ByteLength);
        return JsArrayBuffer.CreateFixedLengthShared(this, block, byteLength);
    }

    /// <summary>
    /// Creates a growable SharedArrayBuffer whose data is a growable Shared Data Block, and whose <c>grow()</c> calls
    /// <paramref name="grow"/> with the buffer and the new byte length (HostGrowSharedArrayBuffer): the callback grows the
    /// block or throws.
    /// </summary>
    /// <exception cref="ArgumentException">The block is not growable.</exception>
    public JsObject CreateGrowableSharedArrayBuffer(JsSharedDataBlock block, Action<JsObject, int> grow)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(grow);
        if (!block.IsGrowable)
            throw new ArgumentException("The Shared Data Block is not growable", nameof(block));

        var buffer = JsArrayBuffer.CreateShared(this, block);
        buffer.HostResize = grow;
        return buffer;
    }

    /// <summary>Creates a typed array or a DataView viewing <paramref name="buffer"/>.</summary>
    /// <param name="kind">The kind of view: <see cref="JsBufferKind.DataView"/> or a typed array.</param>
    /// <param name="buffer">An ArrayBuffer or a SharedArrayBuffer.</param>
    /// <param name="byteOffset">The offset of the view in the buffer.</param>
    /// <param name="length">The number of elements (the byte length of a DataView).</param>
    /// <exception cref="ArgumentException">The byte offset of a typed array is not a multiple of its element size.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The view does not fit in the buffer.</exception>
    public JsObject CreateBufferView(JsBufferKind kind, JsObject buffer, int byteOffset, int length)
    {
        if (buffer is not JsArrayBuffer arrayBuffer)
            throw new ArgumentException("The value is not an ArrayBuffer nor a SharedArrayBuffer", nameof(buffer));

        ArgumentOutOfRangeException.ThrowIfNegative(byteOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        // The atomic operations access the elements of a typed array as aligned integers: as the typed array constructors
        // do, the offset of an element must be a multiple of its size
        var elementSize = kind is >= JsBufferKind.Int8Array and <= JsBufferKind.Float64Array ? BinaryDataOperations.GetElementSize((TypedArrayElementType)(kind - JsBufferKind.Int8Array)) : 1;
        if (byteOffset % elementSize != 0)
            throw new ArgumentException($"The byte offset must be a multiple of the element size ({elementSize.ToString(System.Globalization.CultureInfo.InvariantCulture)})", nameof(byteOffset));

        if (!arrayBuffer.IsDetached && byteOffset + ((long)length * elementSize) > arrayBuffer.ByteLength)
            throw new ArgumentOutOfRangeException(nameof(length), length, "The view does not fit in the buffer");

        using var scope = Engine.Enter();
        return kind switch
        {
            JsBufferKind.DataView => JsDataView.Create(this, arrayBuffer, byteOffset, length),
            >= JsBufferKind.Int8Array and <= JsBufferKind.Float64Array => JsTypedArray.Create(this, (TypedArrayElementType)(kind - JsBufferKind.Int8Array), arrayBuffer, byteOffset, length),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    internal static ErrorType ToErrorType(JsErrorType type) => type switch
    {
        JsErrorType.Error => ErrorType.Error,
        JsErrorType.EvalError => ErrorType.EvalError,
        JsErrorType.RangeError => ErrorType.RangeError,
        JsErrorType.ReferenceError => ErrorType.ReferenceError,
        JsErrorType.SyntaxError => ErrorType.SyntaxError,
        JsErrorType.TypeError => ErrorType.TypeError,
        JsErrorType.UriError => ErrorType.URIError,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
