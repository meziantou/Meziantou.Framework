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

    /// <summary>The methods of the entries of the functions that have other parameters or results than numbers, by signature (see <see cref="CreateEntry"/>).</summary>
    private static readonly ConcurrentDictionary<string, DynamicMethod> EntriesBySignature = new(StringComparer.Ordinal);

    /// <summary>Whether the parameters and the first result of a function are numbers.</summary>
    private static bool HasOnlyNumbers(ReadOnlySpan<ValType> parameters, ReadOnlySpan<ValType> results)
    {
        foreach (var parameter in parameters)
        {
            if (!parameter.IsNumeric)
                return false;
        }

        return results.Length == 0 || results[0].IsNumeric;
    }

    /// <summary>Returns the <c>Invoke</c> method of the delegate of the typed entry of the functions of a type, or null when the functions have too many parameters.</summary>
    private static MethodInfo? GetTypedInvoke(ReadOnlySpan<ValType> parameters, ReadOnlySpan<ValType> results)
    {
        if (parameters.Length < TypedInvokes.Length && HasOnlyNumbers(parameters, results))
            return TypedInvokes[parameters.Length];

        return GetTypedInvokeBySignature(parameters, results);
    }

    private static MethodInfo? GetTypedInvokeBySignature(ReadOnlySpan<ValType> parameters, ReadOnlySpan<ValType> results)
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

    /// <summary>A call of a function of the module whose parameters and first result are numbers (see <see cref="JitCallee"/>).</summary>
    private bool TryEmitNumberCall(CompiledCode code, DefinedType callee, int bottom)
    {
        var count = callee.Parameters.Length;
        if (!HasOnlyNumbers(callee.Parameters, callee.Results) || JitCallee.Get(code, count, callee.Results.Length > 0, ThrowsExceptions) is not { } target)
            return false;

        var callees = _numberCallees[count] ??= [];
        var index = callees.IndexOf(target);
        if (index < 0)
        {
            index = callees.Count;
            callees.Add(target);
        }

        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, ClosureNumberCallees);
        _il.Emit(OpCodes.Ldfld, NumberCalleeFields[count].Callees);
        EmitInt(index);
        _il.Emit(OpCodes.Ldelem_Ref);
        _il.Emit(OpCodes.Ldfld, NumberCalleeFields[count].Entry);
        EmitTypedArguments(bottom, callee.Parameters);
        _il.Emit(OpCodes.Callvirt, TypedInvokes[count]);
        EmitTypedResults(bottom, callee.Results);
        return true;
    }

    private JitNumberCallees CreateNumberCallees()
    {
        return new JitNumberCallees
        {
            Callees0 = Create<JitTyped0>(0),
            Callees1 = Create<JitTyped1>(1),
            Callees2 = Create<JitTyped2>(2),
            Callees3 = Create<JitTyped3>(3),
            Callees4 = Create<JitTyped4>(4),
            Callees5 = Create<JitTyped5>(5),
            Callees6 = Create<JitTyped6>(6),
            Callees7 = Create<JitTyped7>(7),
            Callees8 = Create<JitTyped8>(8),
        };

        JitCallee<T>[] Create<T>(int parameters)
            where T : Delegate
            => _numberCallees[parameters] is { } callees ? callees.ConvertAll(static callee => (JitCallee<T>)callee).ToArray() : [];
    }

    /// <summary>Reads the parameters of a typed method into the locals.</summary>
    private void EmitTypedParameters()
    {
        var argument = 3;
        for (var i = 0; i < _code.ParameterCount; i++)
        {
            EmitLoadArgument(argument++);
            if (_localKinds[i] == ValueKind.V128)
            {
                EmitLoadArgument(argument++);
                _il.Emit(OpCodes.Call, BitsToVector);
            }
            else if (_localKinds[i] != ValueKind.Reference)
            {
                EmitConvert(ValueKind.Bits, _localKinds[i]);
            }

            _il.Emit(OpCodes.Stloc, _locals[i]);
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
            if (parameters[i].Code == ValueCode.V128)
            {
                // The caller wrote the bits of the vectors
                _il.Emit(OpCodes.Ldloc, StackA(bottom + i));
                _il.Emit(OpCodes.Ldloc, StackB(bottom + i)!);
            }
            else
            {
                Load(bottom + i, parameters[i].IsRef ? ValueKind.Reference : ValueKind.Bits);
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
            EmitCheckPendingException();
            return;
        }

        if (results[0].IsRef)
        {
            _il.Emit(OpCodes.Stloc, StackR(bottom)!);
        }
        else if (results[0].IsNumeric)
        {
            _il.Emit(OpCodes.Stloc, StackA(bottom));
        }
        else
        {
            _il.Emit(OpCodes.Stloc, StackV(bottom));
            _il.Emit(OpCodes.Ldloc, StackV(bottom));
            _il.Emit(OpCodes.Call, VectorLowBits);
            _il.Emit(OpCodes.Stloc, StackA(bottom));
            _il.Emit(OpCodes.Ldloc, StackV(bottom));
            _il.Emit(OpCodes.Call, VectorHighBits);
            _il.Emit(OpCodes.Stloc, StackB(bottom)!);
        }

        // A function that returns with an exception does not write its other results
        EmitCheckPendingException();
        if (results.Length == 1)
            return;

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineStack);
        _il.Emit(OpCodes.Stloc, _slots);
        for (var i = 1; i < results.Length; i++)
        {
            EmitSlotAddress(_slots, _scratch, i);
            EmitLoadSlot(StackA(bottom + i), StackB(bottom + i), StackR(bottom + i));
        }
    }

    /// <summary>Returns the results of a typed method, which are the operands from <paramref name="bottom"/>.</summary>
    private void EmitTypedReturn(int bottom)
    {
        var results = _code.Results;
        if (results.Length > 1)
        {
            MaterializeRange(bottom, bottom + results.Length);
            _il.Emit(OpCodes.Ldarg_1);
            EmitLoadArgument(FpArgument);
            EmitInt(results.Length);
            _il.Emit(OpCodes.Add);
            _il.Emit(OpCodes.Call, MachineJitStack);
            _il.Emit(OpCodes.Stloc, _slots);
            for (var i = 1; i < results.Length; i++)
            {
                EmitSlotAddress(_slots, baseLocal: null, i);
                EmitStoreSlot(StackA(bottom + i), StackB(bottom + i), StackR(bottom + i));
            }
        }

        if (results.Length == 0)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
        }
        else
        {
            Load(bottom, results[0].IsRef ? ValueKind.Reference : results[0].IsNumeric ? ValueKind.Bits : ValueKind.V128);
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

    /// <summary>
    /// Returns the entry of the typed method: it calls the method with the parameters of the stack, and writes the first
    /// result to the stack (the method writes the other ones). The functions of the same signature share its code, because
    /// the JIT of .NET would need as much time to compile an entry as to compile a small function.
    /// </summary>
    private JitFunction CreateEntry(Delegate typed)
    {
        var parameters = _code.Locals.AsSpan(0, _code.ParameterCount);
        if (HasOnlyNumbers(parameters, _code.Results) && JitEntry.Create(typed, _code.Results.Length > 0) is { } entry)
            return entry;

        return CreateEntryBySignature(typed, parameters);
    }

    private JitFunction CreateEntryBySignature(Delegate typed, ReadOnlySpan<ValType> parameters)
    {
        Span<char> signature = stackalloc char[parameters.Length + 1];
        signature[0] = _code.Results.Length == 0 ? '-' : GetSignatureCharacter(_code.Results[0]);
        for (var i = 0; i < parameters.Length; i++)
        {
            signature[i + 1] = GetSignatureCharacter(parameters[i]);
        }

        return EntriesBySignature.GetOrAdd(signature.ToString(), static (signature, invoke) => CreateEntryMethod(signature, invoke), _typedInvoke!).CreateDelegate<JitFunction>(typed);
    }

    /// <summary>Creates the method of the entries of a signature: the result (<c>-</c> when there is none), then the parameters. Its first argument is the delegate of the typed method.</summary>
    private static DynamicMethod CreateEntryMethod(string signature, MethodInfo invoke)
    {
        var entry = new DynamicMethod("wasm$entry$" + signature, typeof(void), [invoke.DeclaringType!, typeof(Machine), typeof(ManagedInstance), typeof(int), typeof(int)], typeof(IlCompiler).Module, skipVisibility: true);
        var il = entry.GetILGenerator();
        var slots = il.DeclareLocal(typeof(Slot[]));
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, MachineStack);
        il.Emit(OpCodes.Stloc, slots);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        for (var i = 1; i < signature.Length; i++)
        {
            EmitLoadPart(i - 1, signature[i] == 'r' ? SlotR : SlotA);
            if (signature[i] == 'v')
            {
                EmitLoadPart(i - 1, SlotB);
            }
        }

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Callvirt, invoke);
        if (signature[0] == '-')
        {
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ret);
            return entry;
        }

        // The stack can be larger than when the method started
        var result = il.DeclareLocal(invoke.ReturnType);
        il.Emit(OpCodes.Stloc, result);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Call, MachineJitStack);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldelema, typeof(Slot));
        if (signature[0] != 'r' && signature.Length > 1 && signature[1] == 'r')
        {
            // The slot has the reference of the first parameter
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stfld, SlotR);
        }

        if (signature[0] == 'v')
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
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Stfld, signature[0] == 'r' ? SlotR : SlotA);
        }

        il.Emit(OpCodes.Ret);
        return entry;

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
