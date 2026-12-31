using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The bytecode interpreter. <see cref="Run"/> executes a frame until it returns or is suspended (yield, await); the
/// calls of ordinary JavaScript functions push frames in the same loop (no .NET recursion), the other calls (built-ins,
/// generators, async functions, proxies...) go through their [[Call]] internal method.
/// </summary>
internal static partial class JsInterpreter
{
    /// <summary>Runs a frame until it returns (the return value) or is suspended (the yielded or awaited value, with <see cref="Frame.State"/> set).</summary>
    public static JsValue Run(Frame entry)
    {
        var engine = entry.Realm.Engine;
        var frame = entry;
        var previousRealm = engine.CurrentRealm;
        engine.SwitchRealm(frame.Realm);
        engine.PushFrame(frame);
        try
        {
            if (entry.PendingThrow)
            {
                // A frame resumed by a rejected await: the exception is thrown at the await
                entry.PendingThrow = false;
                if (!HandleException(ref frame, entry, engine, entry.ResumeValue, location: null, isFaultingFrame: false))
                    throw new JsException(entry.ResumeValue);
            }

            while (true)
            {
                try
                {
                    var result = Execute(ref frame, entry, engine);
                    if (entry.IsConstruct && entry.State == FrameState.Completed)
                    {
                        // The checks of the result of [[Construct]] are done once the function has been left: no handler
                        // of the function can catch them, and the errors are created in the realm of the caller
                        result = GetConstructResult(entry, result, previousRealm ?? entry.Realm);
                    }

                    return result;
                }
                catch (JsException ex) when (HandleException(ref frame, entry, engine, ex.Value, ex.Location, isFaultingFrame: true))
                {
                    // The exception is handled by a frame of the run (an exception filter: an exception that leaves the
                    // run is not caught and rethrown, which would nest the exception dispatch in each .NET level of a deep
                    // recursion through host functions and overflow the stack). The finally blocks of the native calls
                    // ran after the filter: the current realm is the one of the frame of the handler.
                    engine.CurrentRealm = frame.Realm;
                }
            }
        }
        finally
        {
            // The frames of this run that are still on the stack (an exception propagates) are discarded
            while (!ReferenceEquals(frame, entry))
            {
                engine.PopFrame();
                engine.CallDepth--;
                var discarded = frame;
                frame = frame.Parent!;
                engine.FramePool.Return(discarded);
            }

            engine.PopFrame();
            engine.SwitchRealm(previousRealm);
            engine.FramePool.Return(entry);
        }
    }

    /// <summary>The loop of <see cref="Run"/> for an entry frame that is already pushed, from its position: the caller pops it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue RunPushedFrame(Frame entry, JsEngine engine)
    {
        var frame = entry;
        try
        {
            while (true)
            {
                try
                {
                    return Execute(ref frame, entry, engine);
                }
                catch (JsException ex) when (HandleException(ref frame, entry, engine, ex.Value, ex.Location, isFaultingFrame: true))
                {
                    engine.CurrentRealm = frame.Realm;
                }
            }
        }
        finally
        {
            while (!ReferenceEquals(frame, entry))
            {
                engine.PopFrame();
                engine.CallDepth--;
                var discarded = frame;
                frame = frame.Parent!;
                engine.FramePool.Return(discarded);
            }
        }
    }

    /// <summary>Finds the handler of an exception in the frames of the run; false when the exception leaves the entry frame.</summary>
    private static bool HandleException(ref Frame frame, Frame entry, JsEngine engine, JsValue exception, JsSourceLocation? location, bool isFaultingFrame)
    {
        while (true)
        {
            var pc = isFaultingFrame ? frame.Pc : frame.Pc - 1;
            var handlers = frame.Code.Handlers;
            var index = ExceptionHandler.Find(handlers, pc);
            if (index >= 0)
            {
                var handler = handlers[index];
                frame.Sp = frame.StackBase + handler.StackDepth;
                frame.Values[frame.Sp++] = engine.GetLocalThrownValue(exception, frame.Realm);
                frame.Pc = handler.Target;

                // A handler that closes an iterator rethrows the exception where it was thrown (fuzz regression: an
                // error in the body of a for-of loop was located at the end of the body)
                frame.RethrowLocation = handler.Rethrows ? location : null;

                // A handler is never in the strict code of a class definition (statements cannot be in it)
                frame.IsStrict = frame.Code.IsStrict;
                if (handler.EnvironmentRegister >= 0)
                {
                    frame.Environment = (Environment)frame.Values[handler.EnvironmentRegister].Cell!;
                }

                engine.CurrentRealm = frame.Realm;
                return true;
            }

            if (ReferenceEquals(frame, entry))
            {
                frame.State = FrameState.Completed;
                return false;
            }

            frame.State = FrameState.Completed;
            engine.PopFrame();
            engine.CallDepth--;
            var completed = frame;
            frame = frame.Parent!;
            engine.FramePool.Return(completed);
            isFaultingFrame = false;
        }
    }

    /// <summary>Throws an exception that leaves the entry frame from <see cref="Execute"/>.</summary>
    /// <remarks>
    /// On .NET 10, a garbage collection that scans the frame of a method that is throwing can read past the end of the GC
    /// information of the method when it has many calls, which ends the process with an access violation
    /// (https://github.com/dotnet/runtime/issues/138328, fixed in .NET 11): the method that throws must be a small one. The
    /// additional frame makes the exceptions slower, so .NET 11 inlines the throw.
    /// </remarks>
    [DoesNotReturn]
#if NET11_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#else
    [MethodImpl(MethodImplOptions.NoInlining)]
#endif
    private static void ThrowFromExecute(JsException exception) => throw exception;

    /// <summary>Gets the source position of the instruction before the position of a frame (the running instruction, or the call of a caller frame).</summary>
    internal static JsSourceLocation GetLocation(Frame frame) => GetLocation(frame.Code, frame.Pc);

    private static JsSourceLocation GetLocation(FunctionTemplate code, int pc)
    {
        var offset = code.GetSourceOffset(Math.Max(0, pc - 1));
        var (line, column) = code.Source.GetLineAndColumn(Math.Max(0, offset));
        return new JsSourceLocation(code.Source.Url, line, column);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTdz(PropertyKey name) => ThrowHelper.ThrowReferenceError($"Cannot access '{name}' before initialization");

    // The walks through fewer environments are not counted: they take less time than most instructions
    private const int MinDistantEnvironmentDepth = 64;

    private static DeclarativeEnvironment GetEnvironment(Environment environment, int depth)
    {
        if (depth >= MinDistantEnvironmentDepth)
            return GetDistantEnvironment(environment, depth);

        for (var i = 0; i < depth; i++)
        {
            environment = environment.Outer!;
        }

        return (DeclarativeEnvironment)environment;
    }

    /// <summary>
    /// <see cref="GetEnvironment"/> for the code nested in many scopes: the walk counts its work, because the code that
    /// repeats it may have no interrupt point.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DeclarativeEnvironment GetDistantEnvironment(Environment environment, int depth)
    {
        JsEngine.CountCurrentWork(depth);
        for (var i = 0; i < depth; i++)
        {
            environment = environment.Outer!;
        }

        return (DeclarativeEnvironment)environment;
    }

    /// <summary>
    /// The dispatch loop. Only the frequent and simple instructions are implemented here; the others are in separate
    /// methods (<see cref="ExecuteCold"/>). The loop must stay small: the JIT tracks a limited number of locals per method,
    /// and a big method spills <c>pc</c>/<c>sp</c> to the stack, zeroes a large frame in its prologue and stops inlining
    /// the small helpers. The slow paths are calls that take and return values (no <c>ref</c> to the locals of the loop,
    /// which would make them address-exposed).
    /// </summary>
    /// <remarks>
    /// Each call that does not push a frame (a callback of a built-in, a getter...) nests this method. The unoptimized code
    /// that the JIT generates first has a stack slot for each temporary value of each instruction, a frame of 5.5 KB, and a
    /// deep recursion never leaves it: the method is optimized at once, with a frame about 10 times smaller.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static JsValue Execute(ref Frame current, Frame entry, JsEngine engine)
    {
        var frame = current;
        var code = frame.Code.Code;
        var values = frame.Values;
        var pc = frame.Pc;
        var sp = frame.Sp;
        JsValue error;
        Frame? callee;
        if (EnterJitCode(frame.Code, engine))
        {
            RunJitCode(frame, engine);
            pc = frame.Pc;
            sp = frame.Sp;
        }

        while (true)
        {
            frame.Pc = pc;
            var op = (OpCode)code[pc++];
            switch (op)
            {
                // ---- Constants ------------------------------------------------------------------------------------
                case OpCode.PushUndefined:
                    values[sp++] = default;
                    break;
                case OpCode.PushNull:
                    values[sp++] = JsValue.Null;
                    break;
                case OpCode.PushTrue:
                    values[sp++] = JsValue.True;
                    break;
                case OpCode.PushFalse:
                    values[sp++] = JsValue.False;
                    break;
                case OpCode.PushInt:
                    JsValue.StoreNumber(ref values[sp++], code[pc++]);
                    break;
                case OpCode.PushConst:
                    JsValue.Store(ref values[sp++], frame.Code.Constants[code[pc++]]);
                    break;
                case OpCode.PushHole:
                    values[sp++] = JsValue.Hole;
                    break;

                // ---- Stack ----------------------------------------------------------------------------------------
                case OpCode.Pop:
                    sp--;
                    break;
                case OpCode.Dup:
                    JsValue.Store(ref values[sp], values[sp - 1]);
                    sp++;
                    break;
                case OpCode.Dup2:
                    values[sp] = values[sp - 2];
                    values[sp + 1] = values[sp - 1];
                    sp += 2;
                    break;
                case OpCode.Swap:
                    (values[sp - 1], values[sp - 2]) = (values[sp - 2], values[sp - 1]);
                    break;
                case OpCode.Rot3:
                    {
                        // a b c -> c a b
                        var c = values[sp - 1];
                        values[sp - 1] = values[sp - 2];
                        values[sp - 2] = values[sp - 3];
                        values[sp - 3] = c;
                        break;
                    }

                // ---- Registers and environments -------------------------------------------------------------------
                case OpCode.LoadLocal:
                    JsValue.Store(ref values[sp++], values[code[pc++]]);
                    break;
                case OpCode.LoadLocalChecked:
                    {
                        var value = values[code[pc]];
                        if (value.IsHole)
                        {
                            ThrowTdz(frame, code[pc + 1]);
                        }

                        JsValue.Store(ref values[sp++], value);
                        pc += 2;
                        break;
                    }

                case OpCode.StoreLocal:
                    JsValue.Store(ref values[code[pc++]], values[--sp]);
                    break;
                case OpCode.IncrementLocal:
                    {
                        ref var local = ref values[code[pc++]];
                        if (local.IsNumber)
                        {
                            JsValue.StoreNumber(ref local, local.NumberValue + 1);
                        }
                        else
                        {
                            local = Operators.Increment(JsOperations.ToNumeric(local), 1);
                        }

                        break;
                    }

                case OpCode.DecrementLocal:
                    {
                        ref var local = ref values[code[pc++]];
                        if (local.IsNumber)
                        {
                            JsValue.StoreNumber(ref local, local.NumberValue - 1);
                        }
                        else
                        {
                            local = Operators.Increment(JsOperations.ToNumeric(local), -1);
                        }

                        break;
                    }

                case OpCode.StoreLocalChecked:
                    {
                        var register = code[pc];
                        if (values[register].IsHole)
                        {
                            ThrowTdz(frame, code[pc + 1]);
                        }

                        JsValue.Store(ref values[register], values[--sp]);
                        pc += 2;
                        break;
                    }

                case OpCode.LoadContext:
                    JsValue.Store(ref values[sp++], GetEnvironment(frame.Environment, code[pc]).Slots[code[pc + 1]]);
                    pc += 2;
                    break;
                case OpCode.LoadContextChecked:
                    {
                        var value = GetEnvironment(frame.Environment, code[pc]).Slots[code[pc + 1]];
                        if (value.IsHole)
                        {
                            ThrowTdz(frame, code[pc + 2]);
                        }

                        JsValue.Store(ref values[sp++], value);
                        pc += 3;
                        break;
                    }

                case OpCode.StoreContext:
                    JsValue.Store(ref GetEnvironment(frame.Environment, code[pc]).Slots[code[pc + 1]], values[--sp]);
                    pc += 2;
                    break;
                case OpCode.StoreContextChecked:
                    {
                        var slots = GetEnvironment(frame.Environment, code[pc]).Slots;
                        var slot = code[pc + 1];
                        if (slots[slot].IsHole)
                        {
                            ThrowTdz(frame, code[pc + 2]);
                        }

                        JsValue.Store(ref slots[slot], values[--sp]);
                        pc += 3;
                        break;
                    }

                case OpCode.LoadGlobal:
                    JsValue.Store(ref values[sp++], LoadGlobal(frame, code[pc], code[pc + 1]));
                    pc += 2;
                    break;
                case OpCode.StoreGlobal:
                    StoreGlobal(frame, code[pc], code[pc + 2], values[--sp], code[pc + 1] != 0);
                    pc += 3;
                    break;
                case OpCode.PushScope:
                    frame.Environment = new DeclarativeEnvironment((ScopeInfo)frame.Code.Objects[code[pc++]], frame.Environment);
                    break;
                case OpCode.PopScope:
                    frame.Environment = frame.Environment.Outer!;
                    break;
                case OpCode.CopyScope:
                    {
                        // CreatePerIterationEnvironment: a copy only when a function object captured the bindings of the
                        // iteration (otherwise, nothing can observe that the next iteration uses the same environment)
                        var environment = (DeclarativeEnvironment)frame.Environment;
                        if (environment.IsCaptured)
                        {
                            frame.Environment = environment.Copy();
                        }

                        break;
                    }

                case OpCode.LoadArgument:
                    {
                        // The arguments are stored after the registers
                        var index = code[pc++];
                        JsValue.Store(ref values[sp++], (uint)index < (uint)frame.ArgumentCount ? values[frame.Code.RegisterCount + index] : default);
                        break;
                    }

                case OpCode.LoadArgumentsLength:
                    JsValue.StoreNumber(ref values[sp++], frame.ArgumentCount);
                    break;
                case OpCode.LoadArgumentsElement:
                    {
                        // An index of an argument (the parameters do not change), or the property of an arguments object
                        var key = values[sp - 1];
                        if (key.IsNumber && key.NumberValue is var number && (uint)number < (uint)frame.ArgumentCount && (uint)number == number)
                        {
                            values[sp - 1] = values[frame.Code.RegisterCount + (int)(uint)number];
                        }
                        else
                        {
                            JsValue.Store(ref values[sp - 1], GetArgumentsProperty(frame, key, mapped: code[pc] != 0));
                        }

                        pc++;
                        break;
                    }

                case OpCode.LoadThis:
                    {
                        var thisValue = frame.This;
                        if (thisValue.IsHole)
                        {
                            ThrowThisNotInitialized();
                        }

                        values[sp++] = thisValue;
                        break;
                    }

                // ---- Operators ------------------------------------------------------------------------------------
                case OpCode.Add:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        if (left.IsNumber && right.IsNumber)
                        {
                            JsValue.StoreNumber(ref values[sp - 1], left.NumberValue + right.NumberValue);
                        }
                        else
                        {
                            values[sp - 1] = Operators.Add(left, right);
                        }

                        break;
                    }

                case OpCode.Subtract:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        if (left.IsNumber && right.IsNumber)
                        {
                            JsValue.StoreNumber(ref values[sp - 1], left.NumberValue - right.NumberValue);
                        }
                        else
                        {
                            values[sp - 1] = Operators.Binary(op, left, right);
                        }

                        break;
                    }

                case OpCode.Multiply:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        if (left.IsNumber && right.IsNumber)
                        {
                            JsValue.StoreNumber(ref values[sp - 1], left.NumberValue * right.NumberValue);
                        }
                        else
                        {
                            values[sp - 1] = Operators.Binary(op, left, right);
                        }

                        break;
                    }

                case OpCode.Divide:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        if (left.IsNumber && right.IsNumber)
                        {
                            JsValue.StoreNumber(ref values[sp - 1], left.NumberValue / right.NumberValue);
                        }
                        else
                        {
                            values[sp - 1] = Operators.Binary(op, left, right);
                        }

                        break;
                    }

                case OpCode.Modulo:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        if (left.IsNumber && right.IsNumber)
                        {
                            JsValue.StoreNumber(ref values[sp - 1], Operators.Modulo(left.NumberValue, right.NumberValue));
                        }
                        else
                        {
                            values[sp - 1] = Operators.Binary(op, left, right);
                        }

                        break;
                    }

                case OpCode.Equal:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue == right.NumberValue : JsOperations.IsLooselyEqual(left, right)) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.NotEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue == right.NumberValue : JsOperations.IsLooselyEqual(left, right)) ? JsValue.False : JsValue.True;
                        break;
                    }

                case OpCode.StrictEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber ? right.IsNumber && left.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(left, right)) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.StrictNotEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber ? right.IsNumber && left.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(left, right)) ? JsValue.False : JsValue.True;
                        break;
                    }

                case OpCode.LessThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue < right.NumberValue : Operators.LessThan(left, right, leftFirst: true) is true) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.GreaterThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue > right.NumberValue : Operators.LessThan(right, left, leftFirst: false) is true) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.LessThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue <= right.NumberValue : Operators.LessThan(right, left, leftFirst: false) is false) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.GreaterThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp--;
                        values[sp - 1] = (left.IsNumber && right.IsNumber ? left.NumberValue >= right.NumberValue : Operators.LessThan(left, right, leftFirst: true) is false) ? JsValue.True : JsValue.False;
                        break;
                    }

                case OpCode.Negate:
                    {
                        var value = values[sp - 1];
                        values[sp - 1] = value.IsNumber ? new JsValue(-value.NumberValue) : Operators.Negate(value);
                        break;
                    }

                case OpCode.ToNumeric:
                    if (!values[sp - 1].IsNumber)
                    {
                        values[sp - 1] = JsOperations.ToNumeric(values[sp - 1]);
                    }

                    break;
                case OpCode.LogicalNot:
                    values[sp - 1] = ToBoolean(values[sp - 1]) ? JsValue.False : JsValue.True;
                    break;
                case OpCode.TypeOf:
                    values[sp - 1] = JsValue.FromJsString(Operators.TypeOf(values[sp - 1]));
                    break;
                case OpCode.Increment:
                    {
                        var value = values[sp - 1];
                        values[sp - 1] = value.IsNumber ? new JsValue(value.NumberValue + 1) : Operators.Increment(value, 1);
                        break;
                    }

                case OpCode.Decrement:
                    {
                        var value = values[sp - 1];
                        values[sp - 1] = value.IsNumber ? new JsValue(value.NumberValue - 1) : Operators.Increment(value, -1);
                        break;
                    }

                // ---- Control flow ---------------------------------------------------------------------------------
                case OpCode.Jump:
                    goto TakeJump;

                case OpCode.JumpIfTrue:
                    if (ToBoolean(values[--sp]))
                        goto TakeJump;

                    pc++;
                    break;
                case OpCode.JumpIfFalse:
                    if (!ToBoolean(values[--sp]))
                        goto TakeJump;

                    pc++;
                    break;

                // The comparisons followed by a conditional jump: the numbers inline, the other values in a call
                case OpCode.JumpIfLessThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? left.NumberValue < right.NumberValue : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfNotLessThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? !(left.NumberValue < right.NumberValue) : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfLessThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? left.NumberValue <= right.NumberValue : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfNotLessThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? !(left.NumberValue <= right.NumberValue) : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfGreaterThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? left.NumberValue > right.NumberValue : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfNotGreaterThan:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? !(left.NumberValue > right.NumberValue) : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfGreaterThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? left.NumberValue >= right.NumberValue : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfNotGreaterThanOrEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber && right.IsNumber ? !(left.NumberValue >= right.NumberValue) : CompareForJump(op, left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfStrictEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (left.IsNumber ? right.IsNumber && left.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(left, right))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfStrictNotEqual:
                    {
                        var left = values[sp - 2];
                        var right = values[sp - 1];
                        sp -= 2;
                        if (!(left.IsNumber ? right.IsNumber && left.NumberValue == right.NumberValue : JsOperations.IsStrictlyEqual(left, right)))
                            goto TakeJump;

                        pc++;
                        break;
                    }

                case OpCode.JumpIfTrueKeep:
                    if (ToBoolean(values[sp - 1]))
                    {
                        pc = code[pc];
                    }
                    else
                    {
                        pc++;
                    }

                    break;
                case OpCode.JumpIfFalseKeep:
                    if (ToBoolean(values[sp - 1]))
                    {
                        pc++;
                    }
                    else
                    {
                        pc = code[pc];
                    }

                    break;
                case OpCode.Throw:
                    {
                        var exception = values[--sp];
                        frame.Sp = sp;
                        var location = frame.RethrowLocation ?? GetLocation(frame.Code, pc);
                        frame.RethrowLocation = null;
                        if (!HandleException(ref current, entry, engine, exception, location, isFaultingFrame: true))
                            ThrowFromExecute(new JsException(exception, location));

                        frame = current;
                        code = frame.Code.Code;
                        values = frame.Values;
                        pc = frame.Pc;
                        sp = frame.Sp;
                        if (HasJitCode(frame.Code, engine))
                            goto RunJit;

                        break;
                    }

                case OpCode.Return:
                    {
                        var result = values[--sp];
                        if (frame.IsConstruct && !ReferenceEquals(frame, entry))
                        {
                            result = GetConstructResult(frame, result, frame.Parent!.Realm);
                        }

                        frame.State = FrameState.Completed;
                        if (ReferenceEquals(frame, entry))
                            return result;

                        engine.PopFrame();
                        engine.CallDepth--;
                        var completed = frame;
                        frame = frame.Parent!;
                        current = frame;
                        engine.FramePool.Return(completed);
                        engine.SwitchRealm(frame.Realm);
                        code = frame.Code.Code;
                        values = frame.Values;
                        pc = frame.Pc;
                        sp = frame.Sp;
                        JsValue.Store(ref values[sp++], result);
                        if (HasJitCode(frame.Code, engine))
                            goto RunJit;

                        break;
                    }

                // ---- Objects and properties -----------------------------------------------------------------------
                case OpCode.NewObject:
                    values[sp++] = CreateLiteralObject(frame, code[pc++]);
                    break;
                case OpCode.NewArray:
                    values[sp++] = new JsArray(frame.Realm.Intrinsics.ArrayPrototype);
                    break;
                case OpCode.ArrayAppend:
                    sp--;
                    ArrayAppend(values[sp - 1], values[sp]);
                    break;
                case OpCode.NewArgumentList:
                    values[sp++] = new JsValue(new ArgumentList());
                    break;
                case OpCode.ArgumentListAppend:
                    sp--;
                    ((ArgumentList)values[sp - 1].Cell!).Add(values[sp]);
                    break;
                case OpCode.GetProperty:
                    if (values[sp - 1].IsNullOrUndefined)
                    {
                        error = CreateNullishPropertyReadError(frame, code[pc], values[sp - 1]);
                        goto ThrowError;
                    }

                    JsValue.Store(ref values[sp - 1], GetProperty(frame, code[pc], code[pc + 1], values[sp - 1]));
                    pc += 2;
                    break;
                case OpCode.GetMethod:
                    {
                        // object -> function object
                        var target = values[sp - 1];
                        if (target.IsNullOrUndefined)
                        {
                            error = CreateNullishPropertyReadError(frame, code[pc], target);
                            goto ThrowError;
                        }

                        values[sp - 1] = GetProperty(frame, code[pc], code[pc + 1], target);
                        values[sp++] = target;
                        pc += 2;
                        break;
                    }

                case OpCode.SetProperty:
                    sp--;
                    SetProperty(frame, code[pc], code[pc + 1], values[sp - 1], values[sp]);
                    values[sp - 1] = values[sp];
                    pc += 2;
                    break;
                case OpCode.GetElement:
                    sp--;
                    JsValue.Store(ref values[sp - 1], GetElement(frame, code[pc], values[sp - 1], values[sp]));
                    pc++;
                    break;
                case OpCode.SetElement:
                    sp -= 2;
                    SetElement(frame, values[sp - 1], values[sp], values[sp + 1]);
                    values[sp - 1] = values[sp + 1];
                    break;
                case OpCode.DefineField:
                    sp--;
                    DefineField(frame, code[pc], code[pc + 1], values[sp - 1], values[sp]);
                    pc += 2;
                    break;

                // ---- Calls ----------------------------------------------------------------------------------------
                case OpCode.Call:
                case OpCode.TailCall:
                case OpCode.TailCallEval:
                    {
                        var argumentCount = code[pc++];
                        var functionIndex = sp - argumentCount - 2;
                        if (op == OpCode.TailCallEval)
                        {
                            // A closure is never %eval%: the call is an ordinary call
                            if (values[functionIndex].Cell is not JsClosure)
                                goto default;

                            pc++;
                        }

                        sp = functionIndex;
                        if (values[functionIndex].Cell is JsClosure closure && CanRunInline(closure))
                        {
                            frame.Pc = pc;
                            frame.Sp = sp;
                            frame = EnterInlineFrame(frame, CreateCallFrame(closure, values[functionIndex + 1], values.AsSpan(functionIndex + 2, argumentCount), newTarget: null), entry, engine, isTailCall: op != OpCode.Call);
                            current = frame;
                            code = frame.Code.Code;
                            values = frame.Values;
                            pc = frame.Pc;
                            sp = frame.Sp;
                            if (EnterJitCode(frame.Code, engine))
                                goto RunJit;

                            break;
                        }

                        frame.Sp = sp;
                        if (ForwardsCalls(values[functionIndex].Cell))
                        {
                            callee = ForwardCall(frame, pc, functionIndex, values.AsSpan(functionIndex + 2, argumentCount));
                            goto EnterCallee;
                        }

                        if (values[functionIndex].Cell is not JsObject { IsCallable: true } function)
                            goto ThrowCallError;

                        values[sp] = function.CallCompletion(values[functionIndex + 1], values.AsSpan(functionIndex + 2, argumentCount));
                        if (values[sp].Cell is ThrowCompletion)
                            goto ThrowCallError;

                        sp++;
                        break;
                    }

                case OpCode.CallSpread:
                case OpCode.TailCallSpread:
                case OpCode.TailCallEvalSpread:
                    {
                        if (op == OpCode.TailCallEvalSpread)
                        {
                            // A closure is never %eval%: the call is an ordinary call
                            if (values[sp - 3].Cell is not JsClosure)
                                goto default;

                            pc++;
                        }

                        var arguments = GetSpreadArguments(values[--sp]).Values;
                        sp -= 2;
                        if (values[sp].Cell is JsClosure closure && CanRunInline(closure))
                        {
                            frame.Pc = pc;
                            frame.Sp = sp;
                            frame = EnterInlineFrame(frame, CreateCallFrame(closure, values[sp + 1], arguments, newTarget: null), entry, engine, isTailCall: op != OpCode.CallSpread);
                            current = frame;
                            code = frame.Code.Code;
                            values = frame.Values;
                            pc = frame.Pc;
                            sp = frame.Sp;
                            if (EnterJitCode(frame.Code, engine))
                                goto RunJit;

                            break;
                        }

                        frame.Sp = sp;
                        if (ForwardsCalls(values[sp].Cell))
                        {
                            callee = ForwardCall(frame, pc, sp, arguments);
                            goto EnterCallee;
                        }

                        if (values[sp].Cell is not JsObject { IsCallable: true } function)
                            goto ThrowCallError;

                        values[sp] = function.CallCompletion(values[sp + 1], arguments);
                        if (values[sp].Cell is ThrowCompletion)
                            goto ThrowCallError;

                        sp++;
                        break;
                    }

                case OpCode.New:
                case OpCode.NewSpread:
                    {
                        int constructorIndex;
                        int argumentCount;
                        ArgumentList? spreadArguments = null;
                        if (op == OpCode.New)
                        {
                            argumentCount = code[pc++];
                            constructorIndex = sp - argumentCount - 1;
                        }
                        else
                        {
                            spreadArguments = GetSpreadArguments(values[--sp]);
                            constructorIndex = sp - 1;
                            argumentCount = spreadArguments.Values.Length;
                        }

                        sp = constructorIndex;
                        frame.Sp = sp;
                        var arguments = spreadArguments is not null ? spreadArguments.Values : values.AsSpan(constructorIndex + 1, argumentCount);
                        if (values[constructorIndex].Cell is not JsObject { IsConstructor: true } constructor)
                            goto ThrowCallError;

                        if (constructor is JsClosure closure && CanConstructInline(closure))
                        {
                            frame.Pc = pc;
                            frame = PushInlineFrame(frame, CreateConstructFrame(closure, arguments, closure), engine);
                            current = frame;
                            code = frame.Code.Code;
                            values = frame.Values;
                            pc = frame.Pc;
                            sp = frame.Sp;
                            if (EnterJitCode(frame.Code, engine))
                                goto RunJit;

                            break;
                        }

                        if (ForwardsCalls(constructor))
                        {
                            callee = ForwardConstruct(frame, pc, sp, constructor, arguments, constructor);
                            goto EnterCallee;
                        }

                        values[sp] = constructor.ConstructCompletion(arguments, constructor);
                        if (values[sp].Cell is ThrowCompletion)
                            goto ThrowCallError;

                        sp++;
                        break;
                    }

                case OpCode.SuperCall:
                case OpCode.SuperCallSpread:
                case OpCode.SuperCallForward:
                    callee = EnterSuperCall(frame, sp, op);
                    pc = frame.Pc;
                    sp = frame.Sp;
                    goto EnterCallee;

                // ---- Functions ------------------------------------------------------------------------------------
                case OpCode.CreateClosure:
                    values[sp++] = CreateClosure(frame, (FunctionTemplate)frame.Code.Objects[code[pc++]]);
                    break;

                // ---- Generators and async functions ---------------------------------------------------------------
                // A suspended frame keeps its values until it is resumed: the slots above the operand stack are cleared, so
                // that the values the code dropped (e.g. the arguments of the last calls) can be collected meanwhile
                case OpCode.GeneratorStart:
                    frame.Pc = pc;
                    frame.Sp = sp;
                    frame.State = FrameState.SuspendedYield;
                    values.AsSpan(sp).Clear();
                    return default;
                case OpCode.Yield:
                    {
                        var value = values[--sp];
                        frame.Pc = pc;
                        frame.Sp = sp;
                        frame.State = FrameState.SuspendedYield;
                        values.AsSpan(sp).Clear();
                        return value;
                    }

                case OpCode.Await:
                    {
                        var value = values[--sp];
                        frame.Pc = pc;
                        frame.Sp = sp;
                        frame.State = FrameState.SuspendedAwait;
                        values.AsSpan(sp).Clear();
                        return value;
                    }

                default:
                    // frame.Pc is the position of the instruction: the method reads the operands and sets the position of the next instruction
                    sp = ExecuteCold(frame, op, sp);
                    pc = frame.Pc;
                    break;
            }

            continue;

        // A jump whose operand is at pc: a backward jump checks the limits of the script (a loop), and enters the compiled
        // code of the function when it is hot (on-stack replacement: the compiled code starts at the target)
        TakeJump:
            {
                var target = code[pc];
                if (target >= pc)
                {
                    pc = target;
                    continue;
                }

                engine.CountInterruptPoint();
                pc = target;
                if (!EnterJitCode(frame.Code, engine))
                    continue;
            }

        // Runs the compiled code of the frame from pc, then the interpreter runs the instruction the compiled code left to it
        RunJit:
            frame.Pc = pc;
            frame.Sp = sp;
            RunJitCode(frame, engine);
            pc = frame.Pc;
            sp = frame.Sp;
            continue;

        // Pushes the frame of the function that an instruction calls, or continues after the instruction when the call is
        // done (its result is already on the stack)
        EnterCallee:
            if (callee is null)
            {
                if (values[sp].Cell is ThrowCompletion)
                    goto ThrowCallError;

                sp++;
                continue;
            }

            frame.Pc = pc;
            frame.Sp = sp;
            frame = PushInlineFrame(frame, callee, engine);
            current = frame;
            code = frame.Code.Code;
            values = frame.Values;
            pc = frame.Pc;
            sp = frame.Sp;
            if (EnterJitCode(frame.Code, engine))
                goto RunJit;

            continue;

        // The errors of the calls (the error that a built-in function returns, a value that is not callable) and the TypeError of
        // a property of null are handled as a throw statement: a handler of the run does not need a .NET exception
        ThrowCallError:
            frame.Sp = sp;
            ThrowCallError(ref current, entry, engine, sp);
            goto EnterHandler;

        ThrowError:
            {
                frame.Sp = sp;
                var location = engine.GetCurrentLocation();
                if (!HandleException(ref current, entry, engine, error, location, isFaultingFrame: true))
                    ThrowFromExecute(new JsException(error, location));
            }

        EnterHandler:
            frame = current;
            code = frame.Code.Code;
            values = frame.Values;
            pc = frame.Pc;
            sp = frame.Sp;
            if (HasJitCode(frame.Code, engine))
                goto RunJit;
        }
    }

    /// <summary>The condition of a comparison followed by a conditional jump, when the operands are not both numbers.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompareForJump(OpCode op, JsValue left, JsValue right)
    {
        return op switch
        {
            OpCode.JumpIfLessThan => Operators.LessThan(left, right, leftFirst: true) is true,
            OpCode.JumpIfNotLessThan => Operators.LessThan(left, right, leftFirst: true) is not true,
            OpCode.JumpIfLessThanOrEqual => Operators.LessThan(right, left, leftFirst: false) is false,
            OpCode.JumpIfNotLessThanOrEqual => Operators.LessThan(right, left, leftFirst: false) is not false,
            OpCode.JumpIfGreaterThan => Operators.LessThan(right, left, leftFirst: false) is true,
            OpCode.JumpIfNotGreaterThan => Operators.LessThan(right, left, leftFirst: false) is not true,
            OpCode.JumpIfGreaterThanOrEqual => Operators.LessThan(left, right, leftFirst: true) is false,
            _ => Operators.LessThan(left, right, leftFirst: true) is not false,
        };
    }

    /// <summary>ToBoolean with the fast paths of the booleans (the result of the comparisons) inlined in the loop.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ToBoolean(JsValue value)
    {
        var cell = value.Cell;
        if (ReferenceEquals(cell, BooleanCell.True))
            return true;

        if (ReferenceEquals(cell, BooleanCell.False))
            return false;

        return JsOperations.ToBoolean(value);
    }

    /// <summary>The instructions that are not in the dispatch loop: frame.Pc is the position of the instruction, the result is the new stack pointer.</summary>
    private static int ExecuteCold(Frame frame, OpCode op, int sp)
    {
        return op switch
        {
            OpCode.Rot3Reverse => ExecuteRot3Reverse(frame, sp),
            OpCode.Rot4 => ExecuteRot4(frame, sp),
            OpCode.Dup3 => ExecuteDup3(frame, sp),
            OpCode.Rot5 => ExecuteRot5(frame, sp),
            OpCode.LoadImport => ExecuteLoadImport(frame, sp),
            OpCode.ThrowConstAssignLocal => ExecuteThrowConstAssignLocal(frame),
            OpCode.ThrowConstAssignContext => ExecuteThrowConstAssignContext(frame),
            OpCode.LoadGlobalOrUndefined => ExecuteLoadGlobalOrUndefined(frame, sp),
            OpCode.LoadName => ExecuteLoadName(frame, sp),
            OpCode.LoadNameOrUndefined => ExecuteLoadNameOrUndefined(frame, sp),
            OpCode.LoadNameForCall => ExecuteLoadNameForCall(frame, sp),
            OpCode.StoreName => ExecuteStoreName(frame, sp),
            OpCode.DeleteName => ExecuteDeleteName(frame, sp),
            OpCode.InitializeName => ExecuteInitializeName(frame, sp),
            OpCode.PushWith => ExecutePushWith(frame, sp),
            OpCode.SaveEnvironment => ExecuteSaveEnvironment(frame, sp),
            OpCode.RestoreEnvironment => ExecuteRestoreEnvironment(frame, sp),
            OpCode.LoadRestArguments => ExecuteLoadRestArguments(frame, sp),
            OpCode.CreateArguments => ExecuteCreateArguments(frame, sp),
            OpCode.CreateArgumentsForRead => ExecuteCreateArgumentsForRead(frame, sp),
            OpCode.LoadFunction => ExecuteLoadFunction(frame, sp),
            OpCode.LoadNewTarget => ExecuteLoadNewTarget(frame, sp),
            OpCode.LoadHomeObject => ExecuteLoadHomeObject(frame, sp),
            OpCode.LoadGlobalThis => ExecuteLoadGlobalThis(frame, sp),
            OpCode.LoadImportMeta => ExecuteLoadImportMeta(frame, sp),
            OpCode.BindThis => ExecuteBindThis(frame, sp),
            OpCode.CheckThisUninitialized => ExecuteCheckThisUninitialized(frame, sp),
            OpCode.BindThisName => ExecuteBindThisName(frame, sp),
            OpCode.EnterStrictCode => ExecuteSetStrictCode(frame, sp, isStrict: true),
            OpCode.ExitStrictCode => ExecuteSetStrictCode(frame, sp, frame.Code.IsStrict),
            OpCode.Divide => ExecuteBinary(frame, sp, op),
            OpCode.Exponentiate => ExecuteBinary(frame, sp, op),
            OpCode.LeftShift => ExecuteBinary(frame, sp, op),
            OpCode.RightShift => ExecuteBinary(frame, sp, op),
            OpCode.UnsignedRightShift => ExecuteBinary(frame, sp, op),
            OpCode.BitwiseAnd => ExecuteBinary(frame, sp, op),
            OpCode.BitwiseOr => ExecuteBinary(frame, sp, op),
            OpCode.BitwiseXor => ExecuteBinary(frame, sp, op),
            OpCode.InstanceOf => ExecuteInstanceOf(frame, sp),
            OpCode.In => ExecuteIn(frame, sp),
            OpCode.PrivateIn => ExecutePrivateIn(frame, sp),
            OpCode.ToNumber => ExecuteToNumber(frame, sp),
            OpCode.BitwiseNot => ExecuteBitwiseNot(frame, sp),
            OpCode.TemplateToString => ExecuteTemplateToString(frame, sp),
            OpCode.TemplateConcat => ExecuteTemplateConcat(frame, sp),
            OpCode.ToPropertyKey => ExecuteToPropertyKey(frame, sp),
            OpCode.ToObject => ExecuteToObject(frame, sp),
            OpCode.RequireObjectCoercible => ExecuteRequireObjectCoercible(frame, sp),
            OpCode.RequireObjectCoercibleBase => ExecuteRequireObjectCoercibleBase(frame, sp),
            OpCode.ResolveName => ExecuteResolveName(frame, sp),
            OpCode.ResolveGlobal => ExecuteResolveGlobal(frame, sp),
            OpCode.LoadResolved => ExecuteLoadResolved(frame, sp),
            OpCode.StoreResolved => ExecuteStoreResolved(frame, sp),
            OpCode.JumpIfNullishKeep => ExecuteJumpIfNullishKeep(frame, sp),
            OpCode.JumpIfNotNullishKeep => ExecuteJumpIfNotNullishKeep(frame, sp),
            OpCode.JumpIfNotUndefinedKeep => ExecuteJumpIfNotUndefinedKeep(frame, sp),
            OpCode.JumpIfUndefinedPop => ExecuteJumpIfUndefinedPop(frame, sp),
            OpCode.ThrowError => ExecuteThrowError(frame),
            OpCode.Debugger => ExecuteDebugger(frame, sp),
            OpCode.DebugStatement => ExecuteDebugStatement(frame, sp),
            OpCode.ArrayAppendSpread => ExecuteArrayAppendSpread(frame, sp),
            OpCode.ArgumentListAppendSpread => ExecuteArgumentListAppendSpread(frame, sp),
            OpCode.DeleteProperty => ExecuteDeleteProperty(frame, sp),
            OpCode.DeleteElement => ExecuteDeleteElement(frame, sp),
            OpCode.DefineFieldComputed => ExecuteDefineFieldComputed(frame, sp),
            OpCode.DefineMethod => ExecuteDefineMethod(frame, sp),
            OpCode.SetPrototypeLiteral => ExecuteSetPrototypeLiteral(frame, sp),
            OpCode.CopyDataProperties => ExecuteCopyDataProperties(frame, sp),
            OpCode.CopyDataPropertiesExcluding => ExecuteCopyDataPropertiesExcluding(frame, sp),
            OpCode.LoadSuperBase => ExecuteLoadSuperBase(frame, sp),
            OpCode.GetSuperProperty => ExecuteGetSuperProperty(frame, sp),
            OpCode.GetSuperElement => ExecuteGetSuperElement(frame, sp),
            OpCode.SetSuperProperty => ExecuteSetSuperProperty(frame, sp),
            OpCode.SetSuperElement => ExecuteSetSuperElement(frame, sp),
            OpCode.GetPrivate => ExecuteGetPrivate(frame, sp),
            OpCode.SetPrivate => ExecuteSetPrivate(frame, sp),
            OpCode.CallEval => ExecuteCallEval(frame, sp, op),
            OpCode.CallEvalSpread => ExecuteCallEval(frame, sp, op),
            OpCode.TailCallEval => ExecuteCallEval(frame, sp, OpCode.CallEval),
            OpCode.TailCallEvalSpread => ExecuteCallEval(frame, sp, OpCode.CallEvalSpread),
            OpCode.SuperCall => ExecuteSuperCall(frame, sp, op),
            OpCode.SuperCallSpread => ExecuteSuperCall(frame, sp, op),
            OpCode.ImportCall => ExecuteImportCall(frame, sp),
            OpCode.ImportDeferCall => ExecuteImportCall(frame, sp, Modules.ModulePhase.Defer),
            OpCode.ImportSourceCall => ExecuteImportCall(frame, sp, Modules.ModulePhase.Source),
            OpCode.CreateClass => ExecuteCreateClass(frame, sp),
            OpCode.InitializeInstanceElements => ExecuteInitializeInstanceElements(frame, sp),
            OpCode.CreatePrivateName => ExecuteCreatePrivateName(frame, sp),
            OpCode.DefinePrivateMethod => ExecuteDefinePrivateMethod(frame, sp),
            OpCode.SetFieldInitializer => ExecuteSetFieldInitializer(frame, sp),
            OpCode.CallClassStaticInitializer => ExecuteCallClassStaticInitializer(frame, sp),
            OpCode.SetHomeObject => ExecuteSetHomeObject(frame, sp),
            OpCode.DefineAutoAccessor => ExecuteDefineAutoAccessor(frame, sp),
            OpCode.CreateClassDecoration => ExecuteCreateClassDecoration(frame, sp),
            OpCode.AddDecorator => ExecuteAddDecorator(frame, sp),
            OpCode.CreateElementDecoration => ExecuteCreateElementDecoration(frame, sp),
            OpCode.SetDecoratedMethod => ExecuteSetDecoratedMethod(frame, sp),
            OpCode.SetDecoratedKey => ExecuteSetDecoratedKey(frame, sp),
            OpCode.SetDecoratedAccessor => ExecuteSetDecoratedAccessor(frame, sp),
            OpCode.BeginClassDecoration => ExecuteBeginClassDecoration(frame, sp),
            OpCode.ApplyElementDecorators => ExecuteApplyElementDecorators(frame, sp),
            OpCode.ApplyClassDecorators => ExecuteApplyClassDecorators(frame, sp),
            OpCode.RunClassDecorationInitializers => ExecuteRunClassDecorationInitializers(frame, sp),
            OpCode.RunFieldInitializers => ExecuteRunFieldInitializers(frame, sp),
            OpCode.RunExtraInitializers => ExecuteRunExtraInitializers(frame, sp),
            OpCode.DefineClassFieldComputed => ExecuteDefineClassFieldComputed(frame, sp),
            OpCode.DefinePrivateField => ExecuteDefinePrivateField(frame, sp),
            OpCode.SetFunctionName => ExecuteSetFunctionName(frame, sp),
            OpCode.SetFunctionNameComputed => ExecuteSetFunctionNameComputed(frame, sp),
            OpCode.GetTemplateObject => ExecuteGetTemplateObject(frame, sp),
            OpCode.CreateRegExp => ExecuteCreateRegExp(frame, sp),
            OpCode.GetIterator => ExecuteGetIterator(frame, sp),
            OpCode.GetAsyncIterator => ExecuteGetAsyncIterator(frame, sp),
            OpCode.IteratorNext => ExecuteIteratorNext(frame, sp),
            OpCode.IteratorNextOrUndefined => ExecuteIteratorNextOrUndefined(frame, sp),
            OpCode.IteratorRest => ExecuteIteratorRest(frame, sp),
            OpCode.IteratorCallNext => ExecuteIteratorCallNext(frame, sp),
            OpCode.IteratorStepFinish => ExecuteIteratorStepFinish(frame, sp),
            OpCode.IteratorClose => ExecuteIteratorClose(frame, sp),
            OpCode.IteratorCloseOnThrow => ExecuteIteratorCloseOnThrow(frame, sp),
            OpCode.IteratorCallReturn => ExecuteIteratorCallReturn(frame, sp),
            OpCode.ThrowIfNotObject => ExecuteThrowIfNotObject(frame, sp),
            OpCode.IteratorIsDone => ExecuteIteratorIsDone(frame, sp),
            OpCode.IteratorDelegateStep => ExecuteIteratorDelegateStep(frame, sp),
            OpCode.IteratorComplete => ExecuteIteratorComplete(frame, sp),
            OpCode.IteratorValue => ExecuteIteratorValue(frame, sp),
            OpCode.ForInPrepare => ExecuteForInPrepare(frame, sp),
            OpCode.ForInNext => ExecuteForInNext(frame, sp),
            OpCode.CreateIterResult => ExecuteCreateIterResult(frame, sp),
            OpCode.CreateIterResultDone => ExecuteCreateIterResultDone(frame, sp),
            OpCode.GlobalDeclarationInstantiation => ExecuteGlobalDeclarationInstantiation(frame, sp),
            OpCode.EvalDeclarationInstantiation => ExecuteEvalDeclarationInstantiation(frame, sp),
            OpCode.InitializeGlobalLexical => ExecuteInitializeGlobalLexical(frame, sp),
            OpCode.InitializeGlobalFunction => ExecuteInitializeGlobalFunction(frame, sp),
            OpCode.SetVarBinding => ExecuteSetVarBinding(frame, sp),
            OpCode.SetGlobalVar => ExecuteSetGlobalVar(frame, sp),
            OpCode.AddDisposableResource => ExecuteAddDisposableResource(frame, sp),
            OpCode.NewDisposeCapability => ExecuteNewDisposeCapability(frame, sp),
            OpCode.DisposeResources => ExecuteDisposeResources(frame, sp),
            OpCode.AsyncDisposeStart => ExecuteAsyncDisposeStart(frame, sp),
            OpCode.AsyncDisposeNext => ExecuteAsyncDisposeNext(frame, sp),
            OpCode.AsyncDisposeSetResult => ExecuteAsyncDisposeSetResult(frame, sp),
            OpCode.AsyncDisposeFinish => ExecuteAsyncDisposeFinish(frame, sp),
            _ => throw new InvalidOperationException("Unknown opcode " + op),
        };
    }
}
