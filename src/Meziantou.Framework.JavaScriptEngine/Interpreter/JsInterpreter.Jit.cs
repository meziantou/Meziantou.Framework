using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The operations of the code compiled by <see cref="JitCompiler"/>: the instructions of the dispatch loop of
/// <see cref="Execute"/>, with the same semantics, on the slots of the frame given by reference (the compiled code knows
/// the depth of the stack at each instruction). They are small so that the .NET JIT inlines them in the compiled code.
/// The helpers that return false did nothing: the compiled code leaves the instruction to the interpreter (a call that
/// pushes a frame, an error the interpreter throws without a .NET exception...).
/// </summary>
internal static partial class JsInterpreter
{
    /// <summary>Gets whether the code of a frame entered by a call (or a backward jump) runs compiled: it counts the calls and compiles the hot functions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EnterJitCode(FunctionTemplate code, JsEngine engine)
    {
        if (!engine.IsCompilationEnabled)
            return false;

        if (code.JitCode is not null)
            return true;

        if (code.IsJitCompilationAttempted)
            return false;

        var count = code.HotCount + 1;
        code.HotCount = count;
        if (count < engine.CompilationThreshold)
            return false;

        return CompileJitCode(code);
    }

    /// <summary>Gets whether the code of a frame resumed by the interpreter (a return, a handler) runs compiled.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasJitCode(FunctionTemplate code, JsEngine engine) => code.JitCode is not null && engine.IsCompilationEnabled;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompileJitCode(FunctionTemplate code) => code.CompileJitCode() is not null;

    /// <summary>Runs the compiled code of a frame from its position, until an instruction it leaves to the interpreter (frame.Pc and frame.Sp are set).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunJitCode(Frame frame, JsEngine engine) => frame.Code.JitCode!(frame, engine);

    /// <summary>
    /// Counts an exit of a compiled code that keeps the values of its loops with calls in a buffer: each exit copies the
    /// values to the frame, and the next entry copies them back (<see cref="FunctionTemplate.CountJitCodeExit"/>).
    /// </summary>
    internal static void JitCountExit(Frame frame, JsEngine engine) => frame.Code.CountJitCodeExit(engine.CompilationThreshold);

    // ---- Constants and stack -----------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitSwap(ref JsValue a, ref JsValue b) => (a, b) = (b, a);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitRot3(ref JsValue a, ref JsValue b, ref JsValue c)
    {
        // a b c -> c a b
        var top = c;
        c = b;
        b = a;
        a = top;
    }

    // ---- Registers and environments ------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadChecked(Frame frame, ref JsValue destination, JsValue value, int name)
    {
        if (value.IsHole)
        {
            ThrowTdz(frame, name);
        }

        JsValue.Store(ref destination, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitStoreChecked(Frame frame, ref JsValue slot, JsValue value, int name)
    {
        if (slot.IsHole)
        {
            ThrowTdz(frame, name);
        }

        JsValue.Store(ref slot, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitIncrementLocal(ref JsValue local, int delta)
    {
        if (local.IsNumber)
        {
            JsValue.StoreNumber(ref local, local.NumberValue + delta);
        }
        else
        {
            local = Operators.Increment(JsOperations.ToNumeric(local), delta);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadContext(Frame frame, ref JsValue destination, int depth, int slot)
    {
        JsValue.Store(ref destination, GetEnvironment(frame.Environment, depth).Slots[slot]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadContextChecked(Frame frame, ref JsValue destination, int depth, int slot, int name)
    {
        var value = GetEnvironment(frame.Environment, depth).Slots[slot];
        if (value.IsHole)
        {
            ThrowTdz(frame, name);
        }

        JsValue.Store(ref destination, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitStoreContext(Frame frame, JsValue value, int depth, int slot)
    {
        JsValue.Store(ref GetEnvironment(frame.Environment, depth).Slots[slot], value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitStoreContextChecked(Frame frame, JsValue value, int depth, int slot, int name)
    {
        var slots = GetEnvironment(frame.Environment, depth).Slots;
        if (slots[slot].IsHole)
        {
            ThrowTdz(frame, name);
        }

        JsValue.Store(ref slots[slot], value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadGlobal(Frame frame, ref JsValue destination, int name, int cache) => JsValue.Store(ref destination, LoadGlobal(frame, name, cache));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitStoreGlobal(Frame frame, JsValue value, int name, int strict, int cache) => StoreGlobal(frame, name, cache, value, strict != 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitPushScope(Frame frame, int scope)
    {
        frame.Environment = new DeclarativeEnvironment((ScopeInfo)frame.Code.Objects[scope], frame.Environment);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitPopScope(Frame frame) => frame.Environment = frame.Environment.Outer!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitCopyScope(Frame frame)
    {
        var environment = (DeclarativeEnvironment)frame.Environment;
        if (environment.IsCaptured)
        {
            frame.Environment = environment.Copy();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadArgument(Frame frame, JsValue[] values, ref JsValue destination, int index)
    {
        // The arguments are stored after the registers
        JsValue.Store(ref destination, (uint)index < (uint)frame.ArgumentCount ? values[frame.Code.RegisterCount + index] : default);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadArgumentsLength(Frame frame, ref JsValue destination) => JsValue.StoreNumber(ref destination, frame.ArgumentCount);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadArgumentsElement(Frame frame, JsValue[] values, ref JsValue slot, int mapped)
    {
        var key = slot;
        if (key.IsNumber && key.NumberValue is var number && (uint)number < (uint)frame.ArgumentCount && (uint)number == number)
        {
            slot = values[frame.Code.RegisterCount + (int)(uint)number];
        }
        else
        {
            JsValue.Store(ref slot, GetArgumentsProperty(frame, key, mapped: mapped != 0));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadThis(Frame frame, ref JsValue destination)
    {
        var thisValue = frame.This;
        if (thisValue.IsHole)
        {
            ThrowThisNotInitialized();
        }

        destination = thisValue;
    }

    // ---- Operators -----------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitModulo(ref JsValue left, JsValue right)
    {
        var leftValue = left;
        if (leftValue.IsNumber && right.IsNumber)
        {
            JsValue.StoreNumber(ref left, Operators.Modulo(leftValue.NumberValue, right.NumberValue));
        }
        else
        {
            JsValue.StoreFields(ref left, Operators.Binary(OpCode.Modulo, leftValue, right));
        }
    }

    /// <summary>The shifts and the bitwise operators (the operator is a constant of the compiled code: the switch is removed when the helper is inlined).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitBitwise(ref JsValue left, JsValue right, int op)
    {
        var leftValue = left;
        if (leftValue.IsNumber && right.IsNumber)
        {
            var a = ToInt32Fast(leftValue.NumberValue);
            var b = ToInt32Fast(right.NumberValue);
            double result = (OpCode)op switch
            {
                OpCode.LeftShift => a << (b & 0x1F),
                OpCode.RightShift => a >> (b & 0x1F),
                OpCode.UnsignedRightShift => (uint)a >> (b & 0x1F),
                OpCode.BitwiseAnd => a & b,
                OpCode.BitwiseOr => a | b,
                _ => a ^ b,
            };
            JsValue.StoreNumber(ref left, result);
        }
        else
        {
            JsValue.StoreFields(ref left, Operators.Binary((OpCode)op, leftValue, right));
        }
    }

    /// <summary>
    /// ToInt32 of a number: in (-2^63, 2^63), the conversion to long truncates exactly and its low 32 bits are the value
    /// modulo 2^32 (the arithmetic of an int32 overflows the range of int: (h * 31 + i) | 0). A single comparison of the
    /// absolute value: NaN is not below the limit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ToInt32Fast(double value) => Math.Abs(value) < 9223372036854775808.0 ? (int)(long)value : JsOperations.DoubleToInt32(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitBitwiseNot(ref JsValue slot)
    {
        var value = slot;
        if (value.IsNumber)
        {
            JsValue.StoreNumber(ref slot, ~ToInt32Fast(value.NumberValue));
        }
        else
        {
            JsValue.Store(ref slot, Operators.BitwiseNot(value));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitToNumber(ref JsValue slot)
    {
        var value = slot;
        if (!value.IsNumber)
        {
            slot = new JsValue(JsOperations.ToNumber(value));
        }
    }

    /// <summary>(index, literalLength) substitutions[0..index) length value -> substitutions[0..index] length; <paramref name="first"/> is the slot of the first substitution.</summary>
    internal static void JitTemplateToString(ref JsValue first, int index, int literalLength)
        => TemplateToString(unsafe(MemoryMarshal.CreateSpan(ref first, index + 2)), literalLength);

    /// <summary>(count, template) substitutions[0..count) length -> string; <paramref name="first"/> is the slot of the first substitution.</summary>
    internal static void JitTemplateConcat(Frame frame, ref JsValue first, int count, int template)
        => first = JsValue.FromJsString(JsString.ConcatTemplate(((TemplateParts)frame.Code.Objects[template]).Strings, unsafe(MemoryMarshal.CreateReadOnlySpan(ref first, count))));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitEqual(ref JsValue left, JsValue right, int negate)
    {
        var leftValue = left;
        var result = leftValue.IsNumber && right.IsNumber ? leftValue.NumberValue == right.NumberValue : JsOperations.IsLooselyEqual(leftValue, right);
        left = result != (negate != 0) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitStrictEqual(ref JsValue left, JsValue right, int negate)
    {
        var leftValue = left;
        var result = leftValue.IsNumber ? right.IsNumber && leftValue.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(leftValue, right);
        left = result != (negate != 0) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLessThan(ref JsValue left, JsValue right)
    {
        var leftValue = left;
        left = (leftValue.IsNumber && right.IsNumber ? leftValue.NumberValue < right.NumberValue : Operators.LessThan(leftValue, right, leftFirst: true) is true) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitGreaterThan(ref JsValue left, JsValue right)
    {
        var leftValue = left;
        left = (leftValue.IsNumber && right.IsNumber ? leftValue.NumberValue > right.NumberValue : Operators.LessThan(right, leftValue, leftFirst: false) is true) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLessThanOrEqual(ref JsValue left, JsValue right)
    {
        var leftValue = left;
        left = (leftValue.IsNumber && right.IsNumber ? leftValue.NumberValue <= right.NumberValue : Operators.LessThan(right, leftValue, leftFirst: false) is false) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitGreaterThanOrEqual(ref JsValue left, JsValue right)
    {
        var leftValue = left;
        left = (leftValue.IsNumber && right.IsNumber ? leftValue.NumberValue >= right.NumberValue : Operators.LessThan(leftValue, right, leftFirst: true) is false) ? JsValue.True : JsValue.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitNegate(ref JsValue slot)
    {
        var value = slot;
        if (value.IsNumber)
        {
            JsValue.StoreNumber(ref slot, -value.NumberValue);
        }
        else
        {
            JsValue.Store(ref slot, Operators.Negate(value));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitToNumeric(ref JsValue slot)
    {
        if (!slot.IsNumber)
        {
            slot = JsOperations.ToNumeric(slot);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLogicalNot(ref JsValue slot) => slot = ToBoolean(slot) ? JsValue.False : JsValue.True;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitTypeOf(ref JsValue slot) => slot = JsValue.FromJsString(Operators.TypeOf(slot));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitIncrement(ref JsValue slot, int delta)
    {
        var value = slot;
        if (value.IsNumber)
        {
            JsValue.StoreNumber(ref slot, value.NumberValue + delta);
        }
        else
        {
            JsValue.Store(ref slot, Operators.Increment(value, delta));
        }
    }

    // ---- Control flow --------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitToBoolean(JsValue value) => ToBoolean(value);

    /// <summary>The condition of a comparison followed by a conditional jump (<see cref="OpCode.JumpIfLessThan"/>...): whether the jump is taken.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitCompareJump(JsValue left, JsValue right, int op)
    {
        var opCode = (OpCode)op;
        if (opCode is OpCode.JumpIfStrictEqual or OpCode.JumpIfStrictNotEqual)
        {
            var equal = left.IsNumber ? right.IsNumber && left.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(left, right);
            return equal == (opCode == OpCode.JumpIfStrictEqual);
        }

        if (left.IsNumber && right.IsNumber)
        {
            var l = left.NumberValue;
            var r = right.NumberValue;
            return opCode switch
            {
                OpCode.JumpIfLessThan => l < r,
                OpCode.JumpIfNotLessThan => !(l < r),
                OpCode.JumpIfLessThanOrEqual => l <= r,
                OpCode.JumpIfNotLessThanOrEqual => !(l <= r),
                OpCode.JumpIfGreaterThan => l > r,
                OpCode.JumpIfNotGreaterThan => !(l > r),
                OpCode.JumpIfGreaterThanOrEqual => l >= r,
                _ => !(l >= r),
            };
        }

        return CompareForJump(opCode, left, right);
    }

    // ---- Objects and properties ----------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitNewObject(Frame frame, ref JsValue destination, int slotCount) => destination = CreateLiteralObject(frame, slotCount);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsObject CreateLiteralObject(Frame frame, int slotCount)
    {
        var obj = new JsObject(frame.Realm.Intrinsics.ObjectPrototype);
        if (slotCount != 0)
        {
            obj.ReserveSlots(slotCount);
        }

        return obj;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitNewArray(Frame frame, ref JsValue destination) => destination = new JsArray(frame.Realm.Intrinsics.ArrayPrototype);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitArrayAppend(JsValue array, JsValue value) => ArrayAppend(array, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitNewArgumentList(ref JsValue destination) => destination = new JsValue(new ArgumentList());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitArgumentListAppend(JsValue list, JsValue value) => ((ArgumentList)list.Cell!).Add(value);

    /// <summary>Whether the value of a cell is neither null nor undefined.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitIsNotNullish(JsCell? cell) => cell is not null && !ReferenceEquals(cell, NullCell.Instance);

    /// <summary>object -> function object; false when the object is null or undefined.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitGetMethod(Frame frame, ref JsValue slot, ref JsValue next, int name, int cache)
    {
        var target = slot;
        if (target.IsNullOrUndefined)
            return false;

        slot = GetProperty(frame, name, cache, target);
        next = target;
        return true;
    }

    /// <summary>object -> value: a private member whose name is in an environment.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitGetPrivate(Frame frame, ref JsValue slot, int depth, int index)
    {
        var privateName = GetPrivateName(frame, frame.Values, 0, depth, index);
        JsValue.Store(ref slot, PrivateGet(slot, privateName));
    }

    /// <summary>object value -> value: a private member whose name is in an environment.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitSetPrivate(Frame frame, ref JsValue target, JsValue value, int depth, int index)
    {
        var privateName = GetPrivateName(frame, frame.Values, 0, depth, index);
        PrivateSet(target, privateName, value);
        JsValue.Store(ref target, value);
    }

    /// <summary>value target -> boolean</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitInstanceOf(ref JsValue value, JsValue target) => value = JsValue.FromBoolean(ObjectOperations.InstanceOf(value, target));

    /// <summary>object key -> value: the compiled code stores the result (in the buffer, where it needs no write barrier).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue JitGetElement(Frame frame, JsValue target, JsValue key, int cache) => key.IsNumber ? GetIndexedElement(frame, target, key) : GetElement(frame, cache, target, key);

    /// <summary>object key value -> value: the compiled code stores the result.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue JitSetElement(Frame frame, JsValue target, JsValue key, JsValue value)
    {
        SetElement(frame, target, key, value);
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitDefineField(Frame frame, JsValue target, JsValue value, int name, int cache) => DefineField(frame, name, cache, target, value);

    /// <summary>a -> ToPropertyKey(a): the compiled code stores the result.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue JitToPropertyKey(JsValue value) => value.IsString || value.IsSymbol || value.IsNumber ? value : JsOperations.ToPropertyKey(value).ToJsValue();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitRequireObjectCoercible(JsValue value)
    {
        if (value.IsNullOrUndefined)
        {
            ThrowHelper.ThrowTypeError($"Cannot destructure '{value}' as it is {value}.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitRequireObjectCoercibleBase(JsValue value)
    {
        if (value.IsNullOrUndefined)
        {
            ThrowHelper.ThrowTypeError($"Cannot read properties of {value}");
        }
    }

    // ---- Iteration -----------------------------------------------------------------------------------------------------

    /// <summary>iterable -> iteratorRecord: the compiled code stores the result.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue JitGetIterator(JsValue iterable) => new(IteratorOperations.GetIterator(iterable));

    /// <summary>iteratorRecord -> value; false when the iterator is done (the compiled code pops the record and jumps).</summary>
    internal static bool JitIteratorNext(Frame frame, ref JsValue slot, int sp)
    {
        var record = (IteratorRecord)slot.Cell!;
        frame.Sp = sp;
        if (!IteratorOperations.IteratorStepValue(record, out var value))
            return false;

        slot = value;
        return true;
    }

    // ---- Calls ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// (argc) function thisValue arg1..N -> result, for a call that does not push a frame; false when the interpreter does
    /// the call (a closure whose frame it pushes) or throws its error (a value that is not callable, or the <see
    /// cref="ThrowCompletion"/> that a built-in function returned, which replaces the function: it is not called again).
    /// The slots follow <paramref name="function"/> (in the frame, or in the buffer of the compiled code), and
    /// <paramref name="functionIndex"/> is the index of the function in the values of the frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitCall(Frame frame, ref JsValue function, int argumentCount, int functionIndex)
    {
        if (function.Cell is not JsClosure closure || !CanRunInline(closure))
            return JitTailCall(frame, ref function, argumentCount, functionIndex);

        var arguments = unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref function, 2), argumentCount));
        if (closure.Template.LeafJitCode is not { } leaf)
        {
            if (closure.Template.DirectJitCode is not { } direct || closure.Realm.Engine.DirectCallDepth >= MaxDirectCallDepth)
                return false;

            frame.Sp = functionIndex;
            JsValue.StoreFields(ref function, CallDirectFromCompiledCode(frame, CreateCallFrame(closure, unsafe(Unsafe.Add(ref function, 1)), arguments, newTarget: null), direct, operandCount: 1));
            return true;
        }

        frame.Sp = functionIndex;
        JsValue.StoreFields(ref function, CallLeafFromCompiledCode(frame, CreateLeafCallFrame(closure, unsafe(Unsafe.Add(ref function, 1)), arguments, closure.Realm.Engine), leaf, operandCount: 1));
        return true;
    }

    /// <summary>As <see cref="JitCall"/>, for the large functions.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool JitCallNotInlined(Frame frame, ref JsValue function, int argumentCount, int functionIndex) => JitCall(frame, ref function, argumentCount, functionIndex);

    /// <summary>
    /// As <see cref="JitCall"/>, for a tail call: the interpreter does the calls of the closures, whose frame may replace
    /// the frame of the caller.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitTailCall(Frame frame, ref JsValue function, int argumentCount, int functionIndex)
    {
        var callee = function;
        if (callee.Cell is JsClosure closure ? CanRunInline(closure) : !callee.IsCallable)
            return false;

        var arguments = unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref function, 2), argumentCount));
        if (ForwardsCalls(callee.Cell))
            return JitForwardedCall(frame, ref function, arguments, functionIndex, operandCount: 1);

        frame.Sp = functionIndex;
        JsValue.StoreFields(ref function, ((JsObject)callee.Cell!).CallCompletion(unsafe(Unsafe.Add(ref function, 1)), arguments));
        return function.Cell is not ThrowCompletion;
    }

    /// <summary>
    /// The call of a function that only calls another one (<see cref="ForwardCall"/>), without leaving the compiled code;
    /// false when these calls are too nested: the interpreter then pushes the frames, which does not use the .NET stack.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool JitForwardedCall(Frame frame, ref JsValue function, ReadOnlySpan<JsValue> arguments, int functionIndex, int operandCount)
    {
        var engine = frame.Realm.Engine;
        if (engine.DirectCallDepth >= MaxDirectCallDepth)
            return false;

        var pc = frame.Pc;
        frame.Pc = pc + 1 + operandCount;
        frame.Sp = functionIndex;
        engine.DirectCallDepth++;
        try
        {
            JsValue.StoreFields(ref function, ((JsObject)function.Cell!).CallCompletion(unsafe(Unsafe.Add(ref function, 1)), arguments));
            return function.Cell is not ThrowCompletion;
        }
        catch (Exception) when (RestorePosition(frame, pc))
        {
            throw;
        }
        finally
        {
            engine.DirectCallDepth--;
        }
    }

    /// <summary>As <see cref="JitForwardedCall"/>, for new with a bound function.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool JitForwardedNew(Frame frame, ref JsValue constructorSlot, ReadOnlySpan<JsValue> arguments, int constructorIndex, int operandCount)
    {
        var engine = frame.Realm.Engine;
        if (engine.DirectCallDepth >= MaxDirectCallDepth)
            return false;

        if (constructorSlot.Cell is not JsObject { IsConstructor: true } constructor)
            return false;

        var pc = frame.Pc;
        frame.Pc = pc + 1 + operandCount;
        frame.Sp = constructorIndex;
        engine.DirectCallDepth++;
        try
        {
            JsValue.StoreFields(ref constructorSlot, constructor.Construct(arguments, constructor));
            return true;
        }
        catch (Exception) when (RestorePosition(frame, pc))
        {
            throw;
        }
        finally
        {
            engine.DirectCallDepth--;
        }
    }

    /// <summary>
    /// Calls a leaf function (<see cref="CallLeaf"/>) for an instruction of the compiled code. The
    /// position of the caller is after the call while the callee runs, as for the frames pushed by the interpreter (the
    /// stack traces), and at the call when an exception leaves the callee (the search of a handler).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue CallLeafFromCompiledCode(Frame caller, Frame frame, JitCode code, int operandCount)
    {
        // The position of the caller is set before the check of the depth: the location of its RangeError is the one of the
        // calls of the interpreter
        var engine = frame.Realm.Engine;
        var pc = caller.Pc;
        caller.Pc = pc + 1 + operandCount;
        try
        {
            engine.CheckCallDepth();
        }
        catch (Exception) when (ReturnFrame(engine, frame) || RestorePosition(caller, pc))
        {
            throw;
        }

        try
        {
            return CallLeaf(frame, code, engine);
        }
        catch (Exception) when (RestorePosition(caller, pc))
        {
            throw;
        }

        // (the function did not run: the frame that is reused by its calls would stay in use)
        static bool ReturnFrame(JsEngine engine, Frame frame)
        {
            engine.FramePool.ReturnLeaf(frame, completed: false);
            return false;
        }
    }

    // The largest number of nested direct calls: the next ones push their frames in the loop of the interpreter, so that a
    // deep recursion does not use the .NET stack
    private const int MaxDirectCallDepth = 64;

    /// <summary>As <see cref="CallLeafFromCompiledCode"/>, for a function that is not a leaf (<see cref="CallDirect"/>).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue CallDirectFromCompiledCode(Frame caller, Frame frame, JitCode code, int operandCount)
    {
        var engine = frame.Realm.Engine;
        var pc = caller.Pc;
        caller.Pc = pc + 1 + operandCount;
        try
        {
            engine.CheckCallDepth();
            return CallDirect(frame, code, engine);
        }
        catch (Exception) when (LeaveDirectCall(caller, pc, frame.Code))
        {
            throw;
        }

        // The filter runs before the one of the run of the caller, which searches a handler. The next calls use the
        // interpreter, which finds a handler in the callers without a .NET exception.
        static bool LeaveDirectCall(Frame caller, int pc, FunctionTemplate callee)
        {
            caller.Pc = pc;
            callee.DisableDirectCalls();
            return false;
        }
    }

    /// <summary>
    /// Runs the frame of a call from the compiled code: in the compiled code until its return, or in the interpreter from
    /// the instruction that the compiled code leaves to it. As <see cref="Run"/>. The caller checked the depth of the calls.
    /// </summary>
    private static JsValue CallDirect(Frame frame, JitCode code, JsEngine engine)
    {
        var previousRealm = engine.CurrentRealm;
        engine.CallDepth++;
        engine.DirectCallDepth++;
        engine.SwitchRealm(frame.Realm);
        engine.PushFrame(frame);
        try
        {
            code(frame, engine);
            var result = (OpCode)frame.Code.Code[frame.Pc] == OpCode.Return
                ? frame.Values[frame.Sp - 1]
                : RunPushedFrame(frame, engine);
            return frame.IsConstruct ? GetConstructResult(frame, result, previousRealm ?? frame.Realm) : result;
        }
        finally
        {
            engine.PopFrame();
            engine.SwitchRealm(previousRealm);
            engine.CallDepth--;
            engine.DirectCallDepth--;
            engine.FramePool.Return(frame);
        }
    }

    /// <summary>
    /// Runs a frame whose function runs from its start to its return in the compiled code (<see cref="FunctionTemplate.LeafJitCode"/>),
    /// without the dispatch loop: as <see cref="Run"/>, but the function has no handler. The caller checked the depth of the calls.
    /// </summary>
    private static JsValue CallLeaf(Frame frame, JitCode code, JsEngine engine)
    {
        var previousRealm = engine.CurrentRealm;
        engine.CallDepth++;
        engine.SwitchRealm(frame.Realm);
        engine.PushFrame(frame);
        var completed = false;
        try
        {
            code(frame, engine);
            JsValue result;
            if ((OpCode)frame.Code.Code[frame.Pc] == OpCode.Return)
            {
                result = frame.Values[frame.Sp - 1];
                completed = true;
            }
            else
            {
                // An instruction left to the interpreter: the property of null of a TypeError. The next calls use the
                // interpreter, which finds a handler in the callers without a .NET exception.
                frame.Code.DisableLeafCalls();
                var current = frame;
                result = Execute(ref current, frame, engine);
            }

            return frame.IsConstruct ? GetConstructResult(frame, result, previousRealm ?? frame.Realm) : result;
        }
        finally
        {
            engine.PopFrame();
            engine.SwitchRealm(previousRealm);
            engine.CallDepth--;
            engine.FramePool.ReturnLeaf(frame, completed);
        }
    }

    /// <summary>Creates the frame of the [[Call]] of a leaf function: as <see cref="CreateCallFrame"/>, without a new.target.</summary>
    private static Frame CreateLeafCallFrame(JsClosure closure, JsValue thisArgument, ReadOnlySpan<JsValue> arguments, JsEngine engine)
    {
        var frame = engine.FramePool.RentLeaf(closure, arguments);
        var template = frame.Code;
        if (!template.IsArrow)
        {
            frame.This = template.IsStrict ? thisArgument : CoerceThis(closure.Realm, thisArgument);
        }

        return frame;
    }

    /// <summary>function thisValue argumentList -> result, for a call that does not push a frame; false when the interpreter does the call.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitCallSpread(Frame frame, ref JsValue function, int functionIndex)
    {
        var callee = function;
        if (callee.Cell is JsClosure closure ? CanRunInline(closure) : !callee.IsCallable)
            return false;

        var arguments = GetSpreadArguments(unsafe(Unsafe.Add(ref function, 2))).Values;
        if (ForwardsCalls(callee.Cell))
            return JitForwardedCall(frame, ref function, arguments, functionIndex, operandCount: 0);

        frame.Sp = functionIndex;
        JsValue.StoreFields(ref function, ((JsObject)callee.Cell!).CallCompletion(unsafe(Unsafe.Add(ref function, 1)), arguments));
        return function.Cell is not ThrowCompletion;
    }

    /// <summary>(argc) constructor arg1..N -> object (or constructor argumentList -> object), for a construct that does not push a frame; false when the interpreter does it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool JitNew(Frame frame, ref JsValue constructorSlot, int argumentCount, int spread, int constructorIndex)
    {
        var closure = constructorSlot.Cell as JsClosure;
        JitCode? leaf = null;
        if (closure is not null && CanConstructInline(closure))
        {
            if (!closure.IsConstructor)
                return false;

            leaf = closure.Template.LeafJitCode;
            if (leaf is null)
            {
                if (closure.Template.DirectJitCode is not { } direct || closure.Realm.Engine.DirectCallDepth >= MaxDirectCallDepth)
                    return false;

                frame.Sp = constructorIndex;
                var directArguments = spread != 0
                    ? GetSpreadArguments(unsafe(Unsafe.Add(ref constructorSlot, 1))).Values
                    : unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref constructorSlot, 1), argumentCount));
                JsValue.StoreFields(ref constructorSlot, CallDirectFromCompiledCode(frame, CreateConstructFrame(closure, directArguments, closure), direct, operandCount: 1 - spread));
                return true;
            }
        }

        frame.Sp = constructorIndex;
        var arguments = spread != 0
            ? GetSpreadArguments(unsafe(Unsafe.Add(ref constructorSlot, 1))).Values
            : unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref constructorSlot, 1), argumentCount));
        if (leaf is not null)
        {
            JsValue.StoreFields(ref constructorSlot, CallLeafFromCompiledCode(frame, CreateConstructFrame(closure!, arguments, closure!), leaf, operandCount: 1 - spread));
            return true;
        }

        if (ForwardsCalls(constructorSlot.Cell))
            return JitForwardedNew(frame, ref constructorSlot, arguments, constructorIndex, operandCount: 1 - spread);

        if (constructorSlot.Cell is not JsObject { IsConstructor: true } constructor)
            return false;

        JsValue.StoreFields(ref constructorSlot, constructor.ConstructCompletion(arguments, constructor));
        return constructorSlot.Cell is not ThrowCompletion;
    }

    /// <summary>
    /// Copies the slot of a callee to the frame before the interpreter runs the call: the compiled code only copies the slots
    /// it wrote, not the error that the helper of the call stored in the slot (see <see cref="JitCall"/>).
    /// </summary>
    internal static void JitSpillCallee(Frame frame, ref JsValue callee, int calleeIndex) => frame.Values[calleeIndex] = callee;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitCreateClosure(Frame frame, ref JsValue destination, int template) => destination = CreateClosure(frame, (FunctionTemplate)frame.Code.Objects[template]);

    // ---- The values of the frame, and super -----------------------------------------------------------------------------

    internal static void JitLoadRestArguments(Frame frame, ref JsValue destination, int index) => destination = CreateRestArguments(frame, index);

    internal static void JitCreateArguments(Frame frame, ref JsValue destination, int mapped) => destination = CreateArgumentsObject(frame, mapped != 0);

    internal static void JitCreateArgumentsForRead(Frame frame, ref JsValue destination, int mapped) => destination = CreateArgumentsForRead(frame, mapped != 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadFunction(Frame frame, ref JsValue destination) => destination = frame.Function is { } function ? new JsValue(function) : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitLoadNewTarget(Frame frame, ref JsValue destination) => destination = frame.NewTarget is { } newTarget ? new JsValue(newTarget) : default;

    internal static void JitLoadHomeObject(Frame frame, ref JsValue destination) => destination = frame.Function?.HomeObject is { } home ? new JsValue(home) : default;

    internal static void JitGetTemplateObject(Frame frame, ref JsValue destination, int site) => destination = GetTemplateObject(frame.Realm, (TemplateSite)frame.Code.Objects[site]);

    internal static void JitCreateRegExp(Frame frame, ref JsValue destination, int site) => destination = RegExpBuiltins.RegExpCreate(frame.Realm, (RegExpLiteralSite)frame.Code.Objects[site]);

    internal static void JitLoadSuperBase(ref JsValue slot) => slot = GetSuperBase(slot);

    /// <summary>thisValue superBase -> value</summary>
    internal static void JitGetSuperProperty(Frame frame, ref JsValue thisValue, JsValue superBase, int name) => thisValue = ToSuperBaseObject(superBase).Get(frame.Code.Keys[name], thisValue);

    /// <summary>object constructor -> object</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitInitializeInstanceElements(JsValue obj, JsValue constructor)
    {
        // Most classes have no field and no private method
        if (constructor.Cell is JsClosure { HasInstanceElements: true } closure)
        {
            InitializeInstanceElements((JsObject)obj.Cell!, closure);
        }
    }

    internal static void JitBindThis(Frame frame, JsValue value) => BindThis(frame, value);

    /// <summary>superConstructor newTarget -> this: super(...) with the arguments of the frame.</summary>
    internal static void JitSuperCallForward(Frame frame, ref JsValue superConstructor, JsValue newTarget, int stackPointer)
    {
        frame.Sp = stackPointer;
        superConstructor = SuperCall(frame, frame.Pc + 1, superConstructor, newTarget, frame.Arguments);
    }

    /// <summary>superConstructor newTarget argument1..N -> this, for N up to <see cref="JitCompiler.MaxInlineSuperCallArguments"/> (the arguments after N are not used).</summary>
    internal static void JitSuperCall(Frame frame, ref JsValue superConstructor, JsValue newTarget, JsValue argument1, JsValue argument2, JsValue argument3, int argumentCount, int stackPointer)
    {
        frame.Sp = stackPointer;
        ReadOnlySpan<JsValue> arguments = [argument1, argument2, argument3];
        superConstructor = SuperCall(frame, frame.Pc + 2, superConstructor, newTarget, arguments[..argumentCount]);
    }

    // ---- Properties, iterations and destructuring ----------------------------------------------------------------------

    /// <summary>a b c d -> d a b c</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitRot4(ref JsValue a, ref JsValue b, ref JsValue c, ref JsValue d)
    {
        var last = d;
        d = c;
        c = b;
        b = a;
        a = last;
    }

    internal static void JitIn(ref JsValue key, JsValue target) => key = In(key, target);

    internal static void JitLoadGlobalOrUndefined(Frame frame, ref JsValue destination, int name) => destination = LoadGlobal(frame.Realm, frame.Code.Keys[name], throwIfMissing: false);

    internal static void JitDeleteProperty(Frame frame, ref JsValue target, int name, int strict) => target = DeleteProperty(target, frame.Code.Keys[name], strict != 0);

    internal static void JitDeleteElement(ref JsValue target, JsValue key, int strict) => target = DeleteElement(target, key, strict != 0);

    internal static void JitDefineFieldComputed(JsValue target, JsValue key, JsValue value) => DefineFieldComputed(target, key, value);

    internal static void JitDefineMethod(JsValue target, JsValue key, JsValue function, int kind, int enumerable) => DefineMethod((JsObject)target.Cell!, JsOperations.ToPropertyKey(key), (JsClosure)function.Cell!, kind, enumerable != 0);

    internal static void JitCopyDataProperties(JsValue target, JsValue source) => PropertyOperations.CopyDataProperties((JsObject)target.Cell!, source, []);

    internal static void JitArrayAppendSpread(Frame frame, JsValue array, JsValue iterable, int stackPointer)
    {
        frame.Sp = stackPointer;
        AppendSpread((JsArray)array.Cell!, iterable);
    }

    internal static void JitForInPrepare(ref JsValue slot) => slot = CreateForInEnumerator(slot);

    /// <summary>The next key replaces the enumerator; false when the loop ends.</summary>
    internal static bool JitForInNext(ref JsValue slot)
    {
        if (!((ForInEnumerator)slot.Cell!).MoveNext(out var key))
            return false;

        slot = key;
        return true;
    }

    internal static void JitIteratorNextOrUndefined(ref JsValue slot) => slot = IteratorNextOrUndefined((IteratorRecord)slot.Cell!);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void JitIteratorIsDone(ref JsValue slot) => slot = JsValue.FromBoolean(((IteratorRecord)slot.Cell!).Done);

    internal static void JitIteratorClose(Frame frame, JsValue record, int stackPointer)
    {
        frame.Sp = stackPointer;
        CloseIterator((IteratorRecord)record.Cell!);
    }

    // ---- The buffer of the compiled code -------------------------------------------------------------------------------

    /// <summary>
    /// Copies the registers of the frame to the buffer of the compiled code. The buffer is on the .NET stack: the copy does
    /// not mark the cards of the GC.
    /// </summary>
    internal static void JitLoadRegisters(JsValue[] values, ref JsValue buffer, int registerCount)
    {
        values.AsSpan(0, registerCount).CopyTo(unsafe(MemoryMarshal.CreateSpan(ref buffer, registerCount)));
    }

    /// <summary>Copies the <paramref name="depth"/> slots of the operand stack of the frame to the buffer of the compiled code (after the registers).</summary>
    internal static void JitLoadStack(JsValue[] values, ref JsValue buffer, int registerCount, int stackBase, int depth)
    {
        values.AsSpan(stackBase, depth).CopyTo(unsafe(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buffer, registerCount), depth)));
    }

    /// <summary>
    /// Copies registers and slots of the operand stack (below <paramref name="depth"/>) of the buffer of the compiled code
    /// to the frame, before the interpreter runs an instruction of the frame. <paramref name="registers"/> and
    /// <paramref name="stack"/> have a bit per register or slot the compiled code may have written since the frame was
    /// copied to the buffer (all of them when it is <see cref="ulong.MaxValue"/>). A slot that holds the same cell is not
    /// written again (<see cref="JsValue.Store"/>): the write barrier of the GC runs only for the values that changed.
    /// </summary>
    internal static void JitSpillFrame(JsValue[] values, ref JsValue buffer, ulong registers, ulong stack, int registerCount, int stackBase, int depth)
    {
        Spill(values.AsSpan(0, registerCount), ref buffer, registers);
        Spill(values.AsSpan(stackBase, depth), ref unsafe(Unsafe.Add(ref buffer, registerCount)), stack);

        static void Spill(Span<JsValue> destination, ref JsValue source, ulong mask)
        {
            if (mask == ulong.MaxValue)
            {
                for (var i = 0; i < destination.Length; i++)
                {
                    JsValue.Store(ref destination[i], unsafe(Unsafe.Add(ref source, i)));
                }

                return;
            }

            while (mask != 0)
            {
                var index = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                JsValue.Store(ref destination[index], unsafe(Unsafe.Add(ref source, index)));
            }
        }
    }

    /// <summary>
    /// The exception filter of the compiled code: copies the registers and the whole operand stack to the frame, and does
    /// not catch the exception. A filter runs before the filter of <see cref="Run"/> that finds the handler of the
    /// exception (the first pass of the .NET exception dispatch), which reads the frame. The slots above the stack
    /// pointer are garbage for the interpreter. <paramref name="synced"/> tells what the frame holds while an instruction
    /// of the interpreter runs (1: the stack, 2: the registers), which the instruction may have changed: they are not
    /// copied.
    /// </summary>
    internal static bool JitSpillFrameOnException(JsValue[] values, ref JsValue buffer, int registerCount, int stackBase, int maxStack, int synced)
    {
        var registers = (synced & 2) == 0 ? ulong.MaxValue : 0;
        var stack = (synced & 1) == 0 ? ulong.MaxValue : 0;
        JitSpillFrame(values, ref buffer, registers, stack, registerCount, stackBase, maxStack);
        return false;
    }

    /// <summary>An instruction of <see cref="ExecuteCold"/>: frame.Pc is the position of the instruction; returns the new stack pointer and sets the position of the next instruction.</summary>
    internal static int JitExecuteCold(Frame frame, int op, int sp) => ExecuteCold(frame, (OpCode)op, sp);
}
