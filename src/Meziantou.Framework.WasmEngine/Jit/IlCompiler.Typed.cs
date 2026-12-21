using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The typed entries (<see cref="CompiledCode.Typed"/>): the methods that take the parameters of the function as arguments and
/// return its result, without the stack of the machine. A number is its bits (<see cref="long"/>), a reference is an
/// <see cref="object"/>, and a vector is its low and its high bits (two arguments) or a <see cref="Vector128{T}"/> (the
/// result). The first result is the one of the method; the other ones are in the slots of the stack of the machine, from
/// the slot after the frame pointer.
/// </summary>
internal sealed partial class IlCompiler
{
    /// <summary>The maximum number of arguments for the parameters of a function: a <see cref="Func{TResult}"/> has at most 16 parameters, and four of them are the machine, the instance, the frame pointer and the depth.</summary>
    private const int MaxTypedArguments = 12;

    /// <summary>The methods of the typed entries that have other parameters or results than numbers, by signature (see <see cref="GetTypedInvoke"/>).</summary>
    private static readonly ConcurrentDictionary<string, MethodInfo> TypedInvokesBySignature = new(StringComparer.Ordinal);

    /// <summary>Returns the <c>Invoke</c> method of the delegate of the typed entry of the functions of a type, or null when the functions have too many parameters.</summary>
    private static MethodInfo? GetTypedInvoke(ReadOnlySpan<ValType> parameters, ReadOnlySpan<ValType> results)
    {
        Span<char> signature = stackalloc char[MaxTypedArguments + 1];
        signature[0] = results.Length == 0 ? 'n' : GetSignatureCharacter(results[0]);
        var onlyNumbers = signature[0] == 'n';
        var count = 1;
        foreach (var parameter in parameters)
        {
            var character = GetSignatureCharacter(parameter);
            var arguments = character == 'v' ? 2 : 1;
            if (count + arguments > signature.Length)
                return null;

            // A vector is two numbers
            onlyNumbers &= character != 'r';
            signature.Slice(count, arguments).Fill(character == 'r' ? 'r' : 'n');
            count += arguments;
        }

        if (onlyNumbers && count <= TypedInvokes.Length)
            return TypedInvokes[count - 1];

        return TypedInvokesBySignature.GetOrAdd(signature[..count].ToString(), CreateTypedInvoke);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The Invoke method of a delegate type is never trimmed")]
    private static MethodInfo CreateTypedInvoke(string signature)
    {
        Type[] types = [typeof(Machine), typeof(ManagedInstance), .. signature.Skip(1).Select(GetArgumentType), typeof(int), typeof(int), GetArgumentType(signature[0])];
        return Expression.GetFuncType(types).GetMethod("Invoke")!;
    }

    private static char GetSignatureCharacter(ValType type) => type.IsNumeric ? 'n' : type.IsRef ? 'r' : 'v';

    private static Type GetArgumentType(char character) => character switch
    {
        'r' => typeof(object),
        'v' => typeof(Vector128<byte>),
        _ => typeof(long),
    };

    /// <summary>Reads the parameters of a typed method into the locals.</summary>
    private void EmitTypedParameters()
    {
        var argument = 3;
        for (var i = 0; i < _code.ParameterCount; i++)
        {
            EmitLoadArgument(argument++);
            var type = _code.Locals[i];
            _il.Emit(OpCodes.Stloc, type.IsRef ? _localR[i]! : _localA[i]);
            if (type.Code == ValueCode.V128)
            {
                EmitLoadArgument(argument++);
                _il.Emit(OpCodes.Stloc, _localB[i]!);
            }
        }
    }

    /// <summary>Pushes the arguments of a typed method (after the closure or the delegate): the machine, the instance, the parameters, the frame pointer (the scratch slots) and the depth.</summary>
    private void EmitTypedArguments(int bottom, ReadOnlySpan<ValType> parameters)
    {
        // The callee is a function of the same module: it has the same instance
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        EmitTypedArgumentsAfterInstance(bottom, parameters);
    }

    /// <summary>Pushes the parameters of a typed method, the frame pointer (the scratch slots) and the depth of the callee.</summary>
    private void EmitTypedArgumentsAfterInstance(int bottom, ReadOnlySpan<ValType> parameters)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            _il.Emit(OpCodes.Ldloc, parameters[i].IsRef ? StackR(bottom + i)! : _stackA[bottom + i]);
            if (parameters[i].Code == ValueCode.V128)
            {
                _il.Emit(OpCodes.Ldloc, StackB(bottom + i)!);
            }
        }

        _il.Emit(OpCodes.Ldloc, _scratch);
        EmitLoadArgument(DepthArgument);
        _il.Emit(OpCodes.Ldc_I4_1);
        _il.Emit(OpCodes.Add);
    }

    /// <summary>Pops the value of a typed method, and reads the other results from the scratch slots (the frame of the callee).</summary>
    private void EmitTypedResults(int bottom, ReadOnlySpan<ValType> results)
    {
        if (results.Length == 0)
        {
            _il.Emit(OpCodes.Pop);
            return;
        }

        if (results[0].IsRef)
        {
            _il.Emit(OpCodes.Stloc, StackR(bottom)!);
        }
        else if (results[0].IsNumeric)
        {
            _il.Emit(OpCodes.Stloc, _stackA[bottom]);
        }
        else
        {
            StoreVector(bottom);
            MaterializeRange(bottom, bottom + 1);
            SetBits(bottom, bottom + 1);
        }

        if (results.Length == 1)
            return;

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineStack);
        _il.Emit(OpCodes.Stloc, _slots);
        for (var i = 1; i < results.Length; i++)
        {
            EmitSlotAddress(_slots, _scratch, i);
            EmitLoadSlot(_stackA[bottom + i], StackB(bottom + i), StackR(bottom + i));
        }
    }

    /// <summary>Returns the results of a typed method, which are the operands from <paramref name="bottom"/>.</summary>
    private void EmitTypedReturn(int bottom)
    {
        var results = _code.Results;
        if (results.Length > 1)
        {
            _il.Emit(OpCodes.Ldarg_1);
            EmitLoadArgument(FpArgument);
            EmitInt(results.Length);
            _il.Emit(OpCodes.Add);
            _il.Emit(OpCodes.Call, MachineJitStack);
            _il.Emit(OpCodes.Stloc, _slots);
            for (var i = 1; i < results.Length; i++)
            {
                EmitSlotAddress(_slots, baseLocal: null, i);
                EmitStoreSlot(_stackA[bottom + i], StackB(bottom + i), StackR(bottom + i));
            }
        }

        if (results.Length == 0)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
        }
        else if (results[0].IsRef)
        {
            _il.Emit(OpCodes.Ldloc, StackR(bottom)!);
        }
        else if (results[0].IsNumeric)
        {
            _il.Emit(OpCodes.Ldloc, _stackA[bottom]);
        }
        else
        {
            EmitBitsToVector(_stackA[bottom], StackB(bottom)!);
        }

        if (_inTry)
        {
            _il.Emit(OpCodes.Stloc, _result!);
            _il.Emit(OpCodes.Leave, _returnLabel);
        }
        else
        {
            _il.Emit(OpCodes.Ret);
        }
    }

    /// <summary>Creates the method that calls the typed method with the parameters of the stack, and writes its results to the stack.</summary>
    private JitFunction CreateEntry(JitClosure closure)
    {
        var entry = new DynamicMethod("wasm$" + _code.Name + "$entry", typeof(void), [typeof(JitClosure), typeof(Machine), typeof(ManagedInstance), typeof(int), typeof(int)], typeof(IlCompiler).Module, skipVisibility: true);
        var il = entry.GetILGenerator();
        var slots = il.DeclareLocal(typeof(Slot[]));
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, MachineStack);
        il.Emit(OpCodes.Stloc, slots);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        for (var i = 0; i < _code.ParameterCount; i++)
        {
            var type = _code.Locals[i];
            EmitLoadPart(i, type.IsRef ? SlotR : SlotA);
            if (type.Code == ValueCode.V128)
            {
                EmitLoadPart(i, SlotB);
            }
        }

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Call, _method);
        if (_code.Results.Length == 0)
        {
            il.Emit(OpCodes.Pop);
        }
        else
        {
            // The stack can be larger than when the method started. The method wrote the other results
            var type = _code.Results[0];
            var result = il.DeclareLocal(_method.ReturnType);
            il.Emit(OpCodes.Stloc, result);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Call, MachineJitStack);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldelema, typeof(Slot));
            if (type.Code == ValueCode.V128)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldloc, result);
                il.Emit(OpCodes.Call, VectorHighBits);
                il.Emit(OpCodes.Stfld, SlotB);
                il.Emit(OpCodes.Ldloc, result);
                il.Emit(OpCodes.Call, VectorLowBits);
                il.Emit(OpCodes.Stfld, SlotA);
            }
            else
            {
                if (!type.IsRef && _code.ParameterCount > 0 && _code.Locals[0].IsRef)
                {
                    // The slot has the reference of the first parameter
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stfld, SlotR);
                }

                il.Emit(OpCodes.Ldloc, result);
                il.Emit(OpCodes.Stfld, type.IsRef ? SlotR : SlotA);
            }
        }

        il.Emit(OpCodes.Ret);
        return (JitFunction)entry.CreateDelegate(typeof(JitFunction), closure);

        void EmitLoadPart(int index, FieldInfo part)
        {
            il.Emit(OpCodes.Ldloc, slots);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldelema, typeof(Slot));
            il.Emit(OpCodes.Ldfld, part);
        }
    }
}
