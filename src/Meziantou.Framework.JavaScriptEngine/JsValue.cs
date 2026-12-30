using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A JavaScript value: <c>undefined</c>, <c>null</c>, a boolean, a number, a string, a symbol, a BigInt or an object.
/// The default value is <c>undefined</c>. Numbers are not allocated; the other values reference a <see cref="JsCell"/>.
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public readonly struct JsValue : IEquatable<JsValue>
{
    // null: undefined; NumberCell.Instance: a number (in _number); the other cells are the value itself
    private readonly JsCell? _cell;
    private readonly double _number;

    // The names of the fields, for the compiled code (JitCompiler)
    internal const string CellFieldName = nameof(_cell);
    internal const string NumberFieldName = nameof(_number);

    internal JsCell? Cell => _cell;

    internal JsValue(JsCell? cell)
    {
        _cell = cell;
        _number = 0;
    }

    // The slot of a lazy property: the cell that computes the value, and an index (LazyCell)
    internal JsValue(JsCell cell, int index)
    {
        _cell = cell;
        _number = index;
    }

    /// <summary>Creates a number value.</summary>
    public JsValue(double value)
    {
        _cell = NumberCell.Instance;
        _number = value;
    }

    /// <summary>Gets the <c>undefined</c> value.</summary>
    public static JsValue Undefined => default;

    /// <summary>Gets the <c>null</c> value.</summary>
    public static JsValue Null { get; } = new(NullCell.Instance);

    /// <summary>Gets the <c>true</c> value.</summary>
    public static JsValue True { get; } = new(BooleanCell.True);

    /// <summary>Gets the <c>false</c> value.</summary>
    public static JsValue False { get; } = new(BooleanCell.False);

    /// <summary>The marker of an uninitialized binding (temporal dead zone) or of an array hole. It is never observable.</summary>
    internal static JsValue Hole { get; } = new(HoleCell.Instance);

    /// <summary>Gets the type of the value.</summary>
    public JsValueKind Kind
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Cell is null ? JsValueKind.Undefined : Cell.Kind;
    }

    /// <summary>Gets whether the value is <c>undefined</c>.</summary>
    public bool IsUndefined => Cell is null;

    /// <summary>Gets whether the value is <c>null</c>.</summary>
    public bool IsNull => ReferenceEquals(Cell, NullCell.Instance);

    /// <summary>Gets whether the value is <c>undefined</c> or <c>null</c>.</summary>
    public bool IsNullOrUndefined => Cell is null || ReferenceEquals(Cell, NullCell.Instance);

    /// <summary>Gets whether the value is a boolean.</summary>
    public bool IsBoolean => Cell is BooleanCell;

    /// <summary>Gets whether the value is a number.</summary>
    public bool IsNumber
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ReferenceEquals(Cell, NumberCell.Instance);
    }

    /// <summary>Gets whether the value is a string.</summary>
    public bool IsString => Cell is JsString;

    /// <summary>Gets whether the value is a symbol.</summary>
    public bool IsSymbol => Cell is JsSymbol;

    /// <summary>Gets whether the value is a BigInt.</summary>
    public bool IsBigInt => Cell is JsBigInt;

    /// <summary>Gets whether the value is an object.</summary>
    public bool IsObject => Cell is JsObject;

    /// <summary>Gets whether the value is a function (an object with a [[Call]] internal method).</summary>
    public bool IsCallable => Cell is JsObject obj && obj.IsCallable;

    internal bool IsHole => ReferenceEquals(Cell, HoleCell.Instance);

    /// <summary>Gets the number of a number value.</summary>
    /// <exception cref="InvalidOperationException">The value is not a number (use <see cref="TryGetNumber"/>, or <see cref="JsEngine.ToNumber"/> to convert it).</exception>
    public double AsNumber()
    {
        if (!IsNumber)
            ThrowWrongKind<double>("a number");

        return _number;
    }

    /// <summary>Gets the number of the value; returns false when the value is not a number (no conversion).</summary>
    public bool TryGetNumber(out double value)
    {
        if (IsNumber)
        {
            value = _number;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>Gets the boolean of the value; returns false when the value is not a boolean (no conversion).</summary>
    public bool TryGetBoolean(out bool value)
    {
        if (Cell is BooleanCell cell)
        {
            value = cell.Value;
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>Gets the string of the value; returns false when the value is not a string (no conversion).</summary>
    public bool TryGetString([NotNullWhen(true)] out string? value)
    {
        if (Cell is JsString cell)
        {
            value = cell.ToString();
            return true;
        }

        value = null;
        return false;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private T ThrowWrongKind<T>(string expected) => throw new InvalidOperationException($"The value is not {expected}: it is {DescribeKind(Kind)}");

    private static string DescribeKind(JsValueKind kind) => kind switch
    {
        JsValueKind.Undefined => "undefined",
        JsValueKind.Null => "null",
        JsValueKind.Boolean => "a boolean",
        JsValueKind.Number => "a number",
        JsValueKind.String => "a string",
        JsValueKind.Symbol => "a symbol",
        JsValueKind.BigInt => "a BigInt",
        _ => "an object",
    };

    /// <summary>Gets the number of a value that is known to be a number (no check).</summary>
    internal double NumberValue => _number;

    /// <summary>
    /// Stores a value in a slot of the interpreter (a register, the stack). When the slot already has the same cell (the
    /// numbers: they share <see cref="NumberCell.Instance"/>), only the number is written: storing a reference into a heap
    /// object calls the write barrier of the GC, the main cost of the loops on numbers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store(ref JsValue slot, JsValue value)
    {
        if (ReferenceEquals(slot.Cell, value.Cell))
        {
            SetNumber(ref slot, value._number);
        }
        else
        {
            slot = value;
        }
    }

    /// <summary>Stores a number in a slot of the interpreter (see <see cref="Store"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void StoreNumber(ref JsValue slot, double value)
    {
        if (ReferenceEquals(slot.Cell, NumberCell.Instance))
        {
            SetNumber(ref slot, value);
        }
        else
        {
            slot = new JsValue(value);
        }
    }

    /// <summary>
    /// Stores a value in a slot of the compiled code. The two fields are copied one by one: the code that computed the value
    /// often wrote them separately, and the CPU cannot forward two stores to the 16-byte load of a copy of the whole value
    /// (a stall, much longer on x64 than on Arm64).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void StoreFields(ref JsValue slot, JsValue value)
    {
        ref var cell = ref unsafe(Unsafe.AsRef(in slot._cell));
        cell = value.Cell;
        SetNumber(ref slot, value._number);
    }

    // Whether a function returns a value in a buffer of its caller (the calling convention of Windows x64), not in registers
    private static readonly bool IsReturnedInMemory = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    /// <summary>
    /// Stores the result of an arithmetic operator whose operands are not numbers in a slot of the compiled code. With a
    /// direct copy, the .NET JIT gives the address of the slot to a function that returns its result in memory: the slot
    /// stays in memory in the whole compiled code, even when the call never runs. Where the result is in registers, the
    /// direct copy gives the best code.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void StoreResult(ref JsValue slot, JsValue value)
    {
        if (IsReturnedInMemory)
        {
            StoreFields(ref slot, value);
        }
        else
        {
            slot = value;
        }
    }

    /// <summary>
    /// Writes the number of the value of a slot in place: the fields of a <see cref="JsValue"/> are readonly, but the slot
    /// that holds it is writable, so writing the field through a reference to it is writing a new value to the slot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetNumber(ref JsValue slot, double value) => unsafe(Unsafe.AsRef(in slot._number)) = value;

    /// <summary>Gets the boolean of a boolean value.</summary>
    /// <exception cref="InvalidOperationException">The value is not a boolean (use <see cref="TryGetBoolean"/>, or <see cref="JsEngine.ToBoolean"/> to convert it).</exception>
    public bool AsBoolean() => Cell is BooleanCell cell ? cell.Value : ThrowWrongKind<bool>("a boolean");

    /// <summary>Gets the string of a string value.</summary>
    /// <exception cref="InvalidOperationException">The value is not a string (use <see cref="TryGetString"/>, or <see cref="JsEngine.ToString(JsValue)"/> to convert it).</exception>
    public string AsString() => Cell is JsString cell ? cell.ToString() : ThrowWrongKind<string>("a string");

    internal JsString AsJsString() => (JsString)Cell!;

    /// <summary>Gets the symbol of a symbol value.</summary>
    /// <exception cref="InvalidOperationException">The value is not a symbol.</exception>
    public JsSymbol AsSymbol() => Cell is JsSymbol cell ? cell : ThrowWrongKind<JsSymbol>("a symbol");

    /// <summary>Gets the integer of a BigInt value.</summary>
    /// <exception cref="InvalidOperationException">The value is not a BigInt (use <see cref="JsEngine.ToBigInt"/> to convert it).</exception>
    public BigInteger AsBigInt() => Cell is JsBigInt cell ? cell.Value : ThrowWrongKind<BigInteger>("a BigInt");

    internal JsBigInt AsJsBigInt() => (JsBigInt)Cell!;

    /// <summary>Gets the object of an object value.</summary>
    /// <exception cref="InvalidOperationException">The value is not an object (use <see cref="TryGetObject"/>, or <see cref="JsEngine.ToObject"/> to convert it).</exception>
    public JsObject AsObject() => Cell is JsObject cell ? cell : ThrowWrongKind<JsObject>("an object");

    /// <summary>Gets the object of the value, or null when the value is not an object.</summary>
    public JsObject? TryGetObject() => Cell as JsObject;

    /// <summary>Creates a boolean value.</summary>
    public static JsValue FromBoolean(bool value) => value ? True : False;

    /// <summary>Creates a number value.</summary>
    public static JsValue FromNumber(double value) => new(value);

    /// <summary>Creates a string value.</summary>
    public static JsValue FromString(string value) => new(JsString.Create(value));

    /// <summary>Creates a BigInt value.</summary>
    public static JsValue FromBigInt(BigInteger value) => new(new JsBigInt(value));

    /// <summary>Creates an object value, or <c>null</c> when the object is null.</summary>
    public static JsValue FromObject(JsObject? value) => value is null ? Null : new(value);

    /// <summary>Converts a number to a value.</summary>
    public static implicit operator JsValue(double value) => new(value);

    /// <summary>Converts a number to a value.</summary>
    public static implicit operator JsValue(int value) => new(value);

    /// <summary>Converts a boolean to a value.</summary>
    public static implicit operator JsValue(bool value) => FromBoolean(value);

    /// <summary>Converts a string to a value.</summary>
    public static implicit operator JsValue(string value) => FromString(value);

    /// <summary>Converts an object to a value (<c>null</c> when the object is null).</summary>
    public static implicit operator JsValue(JsObject? value) => FromObject(value);

    /// <summary>Converts a symbol to a value.</summary>
    public static implicit operator JsValue(JsSymbol value) => new(value);

    internal static JsValue FromJsString(JsString value) => new(value);

    /// <summary>Compares two values with the SameValue algorithm (https://tc39.es/ecma262/#sec-samevalue).</summary>
    public bool Equals(JsValue other) => JsOperations.SameValue(this, other);

    /// <summary>Compares the value with another <see cref="JsValue"/> with the SameValue algorithm.</summary>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is JsValue value && Equals(value);

    /// <summary>Gets a hash code consistent with SameValue.</summary>
    public override int GetHashCode()
    {
        return Kind switch
        {
            JsValueKind.Undefined => 0,
            JsValueKind.Number => KeyHash.FromNumber(_number),
            JsValueKind.String => AsJsString().GetHashCode(),
            JsValueKind.BigInt => AsBigInt().GetHashCode(),
            _ => RuntimeHelpers.GetHashCode(Cell!),
        };
    }

    /// <summary>Compares two values with the SameValue algorithm.</summary>
    public static bool operator ==(JsValue left, JsValue right) => left.Equals(right);

    /// <summary>Compares two values with the SameValue algorithm.</summary>
    public static bool operator !=(JsValue left, JsValue right) => !left.Equals(right);

    /// <summary>Returns a representation of the value for debugging; it never runs JavaScript code (use <c>ToString</c> of <see cref="JsOperations"/> for the ToString operation).</summary>
    public override string ToString()
    {
        return Kind switch
        {
            JsValueKind.Undefined => "undefined",
            JsValueKind.Null => "null",
            JsValueKind.Boolean => AsBoolean() ? "true" : "false",
            JsValueKind.Number => NumberFormatting.ToString(_number),
            JsValueKind.String => AsString(),
            JsValueKind.Symbol => AsSymbol().ToString(),
            JsValueKind.BigInt => BigIntOperations.ToString(AsBigInt(), 10),
            _ => Cell is HoleCell ? "<hole>" : "[object " + AsObject().ClassName + "]",
        };
    }

    private string DebuggerDisplay => Kind == JsValueKind.String ? "\"" + AsString() + "\"" : ToString();
}
