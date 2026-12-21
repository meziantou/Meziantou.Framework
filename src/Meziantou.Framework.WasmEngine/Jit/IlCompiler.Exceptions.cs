using System.Reflection.Emit;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The exceptions of WebAssembly. A function of a module that throws exceptions returns the exception that it does not catch
/// in <see cref="Machine._pendingException"/>: its compiled callers read the field after the call, and go to the handler of the
/// call, or return too. An exception of .NET costs microseconds; the code catches the ones of the host functions and of the
/// other modules only. The functions of a module without <c>throw</c> instructions do not read the field: the machine throws
/// the exceptions of the other modules to them.
/// </summary>
internal sealed partial class IlCompiler
{
    // The code that receives an exception: the one of the machine after a call, or the one of _exception
    private Label? _pendingExceptionLabel;
    private Label? _thrownExceptionLabel;

    // The exception that a function with handlers received, and the index of its clause
    private LocalBuilder? _exception;
    private LocalBuilder? _clauseIndex;
    private Label _handlers;

    private bool ThrowsExceptions => _module.ThrowsExceptions;

    /// <summary>After a call: goes to the handler of the exception that the function did not catch, if there is one.</summary>
    private void EmitCheckPendingException()
    {
        if (!ThrowsExceptions)
            return;

        _pendingExceptionLabel ??= _il.DefineLabel();
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldfld, MachinePendingException);
        _il.Emit(OpCodes.Brtrue, _pendingExceptionLabel.Value);
    }

    /// <summary>Throws the exception that is on the stack.</summary>
    private void EmitThrow()
    {
        if (!ThrowsExceptions)
        {
            _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.ToThrowException)));
            _il.Emit(OpCodes.Throw);
            return;
        }

        _exception ??= _il.DeclareLocal(typeof(ManagedException));
        _thrownExceptionLabel ??= _il.DefineLabel();
        _il.Emit(OpCodes.Stloc, _exception);
        _il.Emit(OpCodes.Br, _thrownExceptionLabel.Value);
    }

    /// <summary>Emits the code that receives the exceptions, after the instructions: it goes to their handler, or returns them to the caller.</summary>
    private void EmitPendingException()
    {
        if (_code.Handlers.Length == 0)
        {
            if (_thrownExceptionLabel is { } thrown)
            {
                _il.MarkLabel(thrown);
                EmitSetPendingException();
            }

            if (_pendingExceptionLabel is { } pending)
            {
                _il.MarkLabel(pending);
            }

            if (_thrownExceptionLabel is not null || _pendingExceptionLabel is not null)
            {
                EmitExceptionReturn();
            }

            return;
        }

        if (_pendingExceptionLabel is { } received)
        {
            _il.MarkLabel(received);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Call, MachineTakePendingException);
            _il.Emit(OpCodes.Stloc, _exception!);
        }

        if (_thrownExceptionLabel is { } thrownInTry)
        {
            _il.MarkLabel(thrownInTry);
        }

        if (_pendingExceptionLabel is null && _thrownExceptionLabel is null)
            return;

        var notHandled = _il.DefineLabel();
        EmitFindClause();
        _il.Emit(OpCodes.Ldloc, _clauseIndex!);
        _il.Emit(OpCodes.Ldc_I4_0);
        _il.Emit(OpCodes.Blt, notHandled);
        _il.Emit(OpCodes.Leave, _handlers);
        _il.MarkLabel(notHandled);
        EmitSetPendingException();
        _il.Emit(OpCodes.Leave, _returnLabel);
    }

    private void EmitSetPendingException()
    {
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _exception!);
        _il.Emit(OpCodes.Stfld, MachinePendingException);
    }

    /// <summary>Returns from a method that is not in a try block, with any result: the caller does not read it.</summary>
    private void EmitExceptionReturn()
    {
        if (_typed)
        {
            if (_method.ReturnType == typeof(long))
            {
                _il.Emit(OpCodes.Ldc_I8, 0L);
            }
            else if (_method.ReturnType == typeof(object))
            {
                _il.Emit(OpCodes.Ldnull);
            }
            else
            {
                _il.Emit(OpCodes.Ldloc, _il.DeclareLocal(_method.ReturnType));
            }
        }

        _il.Emit(OpCodes.Ret);
    }

    /// <summary>Finds the clause that handles the exception at the last instruction that can throw (<see cref="_pc"/>).</summary>
    private void EmitFindClause()
    {
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, ClosureCode);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldloc, _pc!);
        _il.Emit(OpCodes.Ldloc, _exception!);
        _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.FindClause)));
        _il.Emit(OpCodes.Stloc, _clauseIndex!);
    }

    /// <summary>The catch block, for the exceptions of .NET: it goes to the handler of the exception, or throws it again.</summary>
    private void EmitCatch()
    {
        var handled = _il.DefineLabel();
        _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.GetException)));
        _il.Emit(OpCodes.Stloc, _exception!);
        EmitFindClause();
        _il.Emit(OpCodes.Ldloc, _clauseIndex!);
        _il.Emit(OpCodes.Ldc_I4_0);
        _il.Emit(OpCodes.Bge, handled);
        _il.Emit(OpCodes.Rethrow);
        _il.MarkLabel(handled);
        _il.Emit(OpCodes.Leave, _handlers);
    }

    /// <summary>The handlers, before the try block: each one gives the values of its clause to the label of the clause, and enters the try block at the label.</summary>
    private void EmitHandlers(Label top)
    {
        _exception = _il.DeclareLocal(typeof(ManagedException));
        _clauseIndex = _il.DeclareLocal(typeof(int));
        _handlers = _il.DefineLabel();
        var payload = _il.DeclareLocal(typeof(Slot[]));
        var unpack = new Label[_clauses.Count];
        for (var i = 0; i < unpack.Length; i++)
        {
            unpack[i] = _il.DefineLabel();
        }

        _il.MarkLabel(_handlers);
        _il.Emit(OpCodes.Ldloc, _clauseIndex!);
        _il.Emit(OpCodes.Switch, unpack);
        _il.Emit(OpCodes.Br, top);
        for (var i = 0; i < _clauses.Count; i++)
        {
            var clause = _clauses[i].Clause;
            _il.MarkLabel(unpack[i]);
            var payloadCount = clause.Kind switch
            {
                CatchKind.Catch => clause.Arity,
                CatchKind.CatchRef => clause.Arity - 1,
                _ => 0,
            };

            if (payloadCount > 0)
            {
                _il.Emit(OpCodes.Ldloc, _exception!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.Payload)));
                _il.Emit(OpCodes.Stloc, payload);
                for (var k = 0; k < payloadCount; k++)
                {
                    _il.Emit(OpCodes.Ldloc, payload);
                    EmitInt(k);
                    _il.Emit(OpCodes.Ldelema, typeof(Slot));
                    EmitLoadSlot(StackA(clause.Height + k), StackB(clause.Height + k), StackR(clause.Height + k));
                }
            }

            if (clause.Kind is CatchKind.CatchRef or CatchKind.CatchAllRef)
            {
                _il.Emit(OpCodes.Ldloc, _exception!);
                _il.Emit(OpCodes.Stloc, StackR(clause.Height + payloadCount)!);
            }

            // The label can be the start of a loop whose only backward branch is the clause
            EmitCheckInterrupt();
            EmitInt(i + 1);
            _il.Emit(OpCodes.Stloc, _entry!);
            _il.Emit(OpCodes.Br, top);
        }
    }
}
