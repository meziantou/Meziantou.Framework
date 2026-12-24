using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

internal static partial class JsInterpreter
{
    // ------------------------------------------------------------------------------------------------------------------
    // Frames
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether a call can push its frame in the current run (an ordinary function: not a generator nor an async function).</summary>
    private static bool CanRunInline(JsClosure closure) => (closure.Template.Flags & (FunctionTemplateFlags.Generator | FunctionTemplateFlags.Async | FunctionTemplateFlags.ClassConstructor)) == 0;

    private static bool CanConstructInline(JsClosure closure) => (closure.Template.Flags & (FunctionTemplateFlags.Generator | FunctionTemplateFlags.Async)) == 0;

    private static Frame PushInlineFrame(Frame caller, Frame callee, JsEngine engine)
    {
        engine.CheckCallDepth();
        engine.CallDepth++;
        if (!ReferenceEquals(callee.Parent, caller))
        {
            // A frame of the pool keeps its last parent
            callee.Parent = caller;
        }

        engine.PushFrame(callee);
        engine.SwitchRealm(callee.Realm);
        return callee;
    }

    /// <summary>
    /// Enters the frame of a call that runs in the current run: on top of the caller, or, for a tail call
    /// (PrepareForTailCall), in place of the caller when it can be replaced (<see cref="CanReplaceFrame"/>).
    /// </summary>
    private static Frame EnterInlineFrame(Frame caller, Frame callee, Frame entry, JsEngine engine, bool isTailCall)
    {
        if (!isTailCall || !CanReplaceFrame(caller, entry))
            return PushInlineFrame(caller, callee, engine);

        // An endless recursion of tail calls is a loop: it checks the limits of the script as a backward jump does
        engine.CountInterruptPoint();

        // The arguments are copied in the frame of the callee: the frame of the caller can go back to the pool
        callee.Parent = caller.Parent;
        engine.PopFrame();
        caller.State = FrameState.Completed;
        engine.FramePool.Return(caller);
        engine.PushFrame(callee);
        engine.SwitchRealm(callee.Realm);
        return callee;
    }

    /// <summary>
    /// Whether the frame of a tail call can replace the frame of its caller (positioned after the call): not the entry
    /// frame of the run (its result is returned to .NET), not a [[Construct]] (its result is checked once it returns),
    /// not a call through another function (<see cref="Frame.IsForwarded"/>), and no handler of the caller covers the call (a
    /// call in a try block: the handler catches the exceptions of the callee).
    /// </summary>
    private static bool CanReplaceFrame(Frame caller, Frame entry)
    {
        if (ReferenceEquals(caller, entry) || caller.IsConstruct || caller.IsForwarded)
            return false;

        return ExceptionHandler.Find(caller.Code.Handlers, caller.Pc - 1) < 0;
    }

    /// <summary>PrepareForOrdinaryCall and OrdinaryCallBindThis: the frame of a call of a closure (from the pool of the engine, except the frames that outlive the call: generators, async functions).</summary>
    private static Frame CreateCallFrame(JsClosure closure, JsValue thisArgument, ReadOnlySpan<JsValue> arguments, JsObject? newTarget, bool pooled = true)
    {
        var template = closure.Template;
        template.EnsureCompiled();
        var realm = closure.Realm;
        var frame = pooled ? realm.Engine.FramePool.Rent(template, realm, closure.Environment, arguments) : new Frame(template, realm, closure.Environment, arguments);
        frame.SetFunction(closure);
        if (newTarget is not null)
        {
            // The new frames and the frames of the pool have no new.target
            frame.NewTarget = newTarget;
        }

        if (!template.IsArrow)
        {
            frame.This = template.IsStrict ? thisArgument : CoerceThis(closure.Realm, thisArgument);
        }

        return frame;
    }

    /// <summary>The this value of a sloppy function: the global this for undefined and null, a wrapper object for the primitives.</summary>
    private static JsValue CoerceThis(JsRealm realm, JsValue thisArgument)
    {
        if (thisArgument.IsNullOrUndefined)
            return realm.GlobalThis;

        if (thisArgument.IsObject)
            return thisArgument;

        return realm.Intrinsics.CreatePrimitiveWrapper(thisArgument);
    }

    /// <summary>The frame of a [[Construct]] of a closure: this is created from new.target (base) or uninitialized (derived).</summary>
    private static Frame CreateConstructFrame(JsClosure closure, ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        JsValue thisValue;
        if (closure.IsDerivedConstructor)
        {
            thisValue = JsValue.Hole;
        }
        else
        {
            var prototype = ObjectOperations.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.ObjectPrototype);
            thisValue = new JsObject(prototype);
        }

        var realm = closure.Realm;
        closure.Template.EnsureCompiled();
        var frame = realm.Engine.FramePool.Rent(closure.Template, realm, closure.Environment, arguments);
        frame.SetFunction(closure);
        frame.NewTarget = newTarget;
        frame.This = thisValue;
        frame.IsConstruct = true;
        return frame;
    }

    /// <summary>
    /// The result of a [[Construct]]: the returned object, or this. The errors are created in the realm of the caller, and
    /// thrown as if by the caller (the handlers of the constructor are skipped).
    /// </summary>
    private static JsValue GetConstructResult(Frame frame, JsValue result, JsRealm callerRealm)
    {
        if (result.IsObject)
            return result;

        if (!frame.Function!.IsDerivedConstructor)
            return frame.This;

        if (result.IsUndefined)
        {
            // The this binding is in the frame (or, when it is in the environment, the compiler has replaced undefined by it)
            result = frame.This;
        }
        else if (!result.IsHole)
        {
            ThrowFromCaller(frame, callerRealm, ErrorType.TypeError, "Derived constructors may only return object or undefined");
        }

        if (result.IsHole)
        {
            ThrowFromCaller(frame, callerRealm, ErrorType.ReferenceError, "Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
        }

        return result;

        [DoesNotReturn]
        static void ThrowFromCaller(Frame frame, JsRealm callerRealm, ErrorType type, string message)
        {
            frame.Pc = -1;
            throw new JsException(new JsValue(callerRealm.CreateError(type, message)));
        }
    }

    /// <summary>[[Call]] of a closure from .NET (a built-in calls a callback...).</summary>
    public static JsValue CallClosure(JsClosure closure, JsValue thisArgument, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var template = closure.Template;
        var engine = closure.Realm.Engine;
        if (template.IsGenerator || template.IsAsync)
            return StartGeneratorOrAsyncFunction(closure, thisArgument, arguments);

        engine.CheckCallDepth();
        if (template.LeafJitCode is { } leaf && engine.IsCompilationEnabled)
            return CallLeaf(newTarget is null ? CreateLeafCallFrame(closure, thisArgument, arguments, engine) : CreateCallFrame(closure, thisArgument, arguments, newTarget), leaf, engine);

        engine.CallDepth++;
        try
        {
            var frame = CreateCallFrame(closure, thisArgument, arguments, newTarget);
            return Run(frame);
        }
        finally
        {
            engine.CallDepth--;
        }
    }

    /// <summary>[[Construct]] of a closure from .NET.</summary>
    public static JsValue ConstructClosure(JsClosure closure, ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        var engine = closure.Realm.Engine;
        engine.CheckCallDepth();
        engine.CallDepth++;
        try
        {
            var previousRealm = engine.CurrentRealm;
            engine.SwitchRealm(closure.Realm);
            Frame frame;
            try
            {
                frame = CreateConstructFrame(closure, arguments, newTarget);
            }
            finally
            {
                engine.SwitchRealm(previousRealm);
            }

            if (closure.Template.LeafJitCode is { } leaf && engine.IsCompilationEnabled)
            {
                // (CallLeaf counts the call, Run does not)
                engine.CallDepth--;
                try
                {
                    return CallLeaf(frame, leaf, engine);
                }
                finally
                {
                    engine.CallDepth++;
                }
            }

            return Run(frame);
        }
        finally
        {
            engine.CallDepth--;
        }
    }

    // The largest number of functions that ForwardCall and ForwardConstruct go through (a call can forward itself without
    // end: with a = [apply, a], apply.apply(apply, a)): the next ones are nested .NET calls, which the limits stop
    private const int MaxForwardedCalls = 64;

    /// <summary>Whether the call of an object only calls another function (see <see cref="ForwardCall"/>).</summary>
    private static bool ForwardsCalls(object? callee) => callee is JsObject function && (function.Flags & ObjectFlags.ForwardsCalls) != 0;

    /// <summary>
    /// Calls a function that only calls another one (a bound function, call, apply), whose slot and the one of its this value
    /// are at <paramref name="functionIndex"/>. When the last function is a closure, returns the frame that the caller pushes:
    /// a recursion through these functions does not use the .NET stack. Otherwise, the result replaces the function (or the
    /// <see cref="ThrowCompletion"/> of its error).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Frame? ForwardCall(Frame frame, int nextPc, int functionIndex, ReadOnlySpan<JsValue> arguments)
    {
        var pc = frame.Pc;
        frame.Pc = nextPc;
        try
        {
            var callee = ForwardCallCore(frame, functionIndex, arguments);
            if (callee is null && frame.Values[functionIndex].Cell is ThrowCompletion)
            {
                // The position is the one of the call that throws the error
                frame.Pc = pc;
            }

            return callee;
        }
        catch (Exception) when (RestorePosition(frame, pc))
        {
            throw;
        }
    }

    /// <summary>
    /// Restores the position of a frame when an exception leaves the call it runs, in an exception filter that does not catch
    /// it: the position is after the call while the callee runs (the stack traces, as for the frames pushed by the
    /// interpreter), and at the call when the run of the frame searches a handler (its filter runs after this one).
    /// </summary>
    private static bool RestorePosition(Frame caller, int pc)
    {
        caller.Pc = pc;
        return false;
    }

    private static Frame? ForwardCallCore(Frame frame, int functionIndex, ReadOnlySpan<JsValue> arguments)
    {
        ref var slot = ref frame.Values[functionIndex];
        var callee = (JsObject)slot.Cell!;
        var thisValue = frame.Values[functionIndex + 1];

        // The callee copies the arguments: a short list does not need an array
        var buffer = default(JitFrameBuffers.Buffer8);
        scoped var args = arguments;
        JsRealm? callerRealm = null;
        for (var i = 0; i < MaxForwardedCalls && (callee.Flags & ObjectFlags.ForwardsCalls) != 0; i++)
        {
            if (callee is JsBoundFunction bound)
            {
                callee = bound.BoundTargetFunction;
                thisValue = bound.BoundThis;
                args = bound.GetTargetArguments(args);
                continue;
            }

            // The built-in throws the TypeError of a value that is not callable
            var builtin = (JsBuiltinFunction)callee;
            var isReflectApply = builtin.Forwarding is CallForwarding.ReflectApply;
            if ((isReflectApply ? GetArgument(args, 0) : thisValue).Cell is not JsObject { IsCallable: true } target)
                break;

            if (builtin.Forwarding is CallForwarding.FunctionCall)
            {
                thisValue = GetArgument(args, 0);
                args = args.Length > 1 ? args[1..] : [];
            }
            else
            {
                thisValue = GetArgument(args, isReflectApply ? 1 : 0);
                var list = GetArgument(args, isReflectApply ? 2 : 1);
                args = !isReflectApply && list.IsNullOrUndefined ? [] : CreateArgumentList(builtin, list, buffer);
            }

            callee = target;
            callerRealm = builtin.Realm;
        }

        if (callee is JsClosure closure && CanRunInline(closure))
        {
            var calleeFrame = CreateCallFrame(closure, thisValue, args, newTarget: null);
            calleeFrame.IsForwarded = true;
            return calleeFrame;
        }

        // The caller of the function is the last built-in: a function of the host or a proxy can use its realm (a bound function
        // does not have an execution context)
        var engine = frame.Realm.Engine;
        var previousRealm = engine.CurrentRealm;
        if (callerRealm is null || ReferenceEquals(callerRealm, previousRealm))
        {
            slot = callee.CallCompletion(thisValue, args);
            return null;
        }

        engine.SwitchRealm(callerRealm);
        try
        {
            slot = callee.CallCompletion(thisValue, args);
        }
        finally
        {
            engine.SwitchRealm(previousRealm);
        }

        return null;

        static JsValue GetArgument(ReadOnlySpan<JsValue> arguments, int index) => arguments.Length > index ? arguments[index] : default;

        // The getters of the list run, and its errors are created, as in a call of the built-in
        static ReadOnlySpan<JsValue> CreateArgumentList(JsBuiltinFunction builtin, JsValue list, Span<JsValue> buffer)
        {
            var engine = builtin.Realm.Engine;
            var previousRealm = engine.EnterNativeCall(builtin.Realm);
            try
            {
                return PropertyOperations.CreateListFromArrayLike(list, buffer);
            }
            finally
            {
                engine.ExitNativeCall(previousRealm);
            }
        }
    }

    /// <summary>
    /// [[Construct]] for an instruction (super(...), or new with a bound function): as <see cref="ForwardCall"/>, returns the
    /// frame that the caller pushes, or stores the result at <paramref name="resultIndex"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Frame? ForwardConstruct(Frame frame, int nextPc, int resultIndex, JsObject constructor, ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        var pc = frame.Pc;
        frame.Pc = nextPc;
        try
        {
            var callee = ForwardConstructCore(frame, resultIndex, constructor, arguments, newTarget);
            if (callee is null && frame.Values[resultIndex].Cell is ThrowCompletion)
            {
                frame.Pc = pc;
            }

            return callee;
        }
        catch (Exception) when (RestorePosition(frame, pc))
        {
            throw;
        }
    }

    private static Frame? ForwardConstructCore(Frame frame, int resultIndex, JsObject constructor, ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        for (var i = 0; i < MaxForwardedCalls && constructor is JsBoundFunction bound; i++)
        {
            if (ReferenceEquals(newTarget, bound))
            {
                newTarget = bound.BoundTargetFunction;
            }

            constructor = bound.BoundTargetFunction;
            arguments = bound.GetTargetArguments(arguments);
        }

        if (constructor is not JsClosure closure || !CanConstructInline(closure))
        {
            frame.Values[resultIndex] = constructor.ConstructCompletion(arguments, newTarget);
            return null;
        }

        // The prototype of new.target is read in the realm of the constructor, as in ConstructClosure
        var engine = closure.Realm.Engine;
        var previousRealm = engine.CurrentRealm;
        if (ReferenceEquals(previousRealm, closure.Realm))
            return CreateConstructFrame(closure, arguments, newTarget);

        engine.SwitchRealm(closure.Realm);
        try
        {
            return CreateConstructFrame(closure, arguments, newTarget);
        }
        finally
        {
            engine.SwitchRealm(previousRealm);
        }
    }

    /// <summary>
    /// Throws the error of the running call instruction without a .NET exception: the frame of the handler becomes the current
    /// one, or a <see cref="JsException"/> is thrown when no frame of the run has a handler. The slot of the callee, at
    /// <paramref name="calleeIndex"/>, has the error that the function returned (<see cref="ThrowCompletion"/>), or the value that
    /// is not callable (or not a constructor).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCallError(ref Frame current, Frame entry, JsEngine engine, int calleeIndex)
    {
        var frame = current;
        JsValue error;
        JsSourceLocation? location;
        ref var callee = ref frame.Values[calleeIndex];
        if (callee.Cell is ThrowCompletion completion)
        {
            // (the frame can stay in the pool: it does not keep the error)
            callee = default;
            error = completion.Error;
            location = completion.Location;
        }
        else
        {
            var kind = (OpCode)frame.Code.Code[frame.Pc] is OpCode.New or OpCode.NewSpread ? "constructor" : "function";
            error = new JsValue(engine.CurrentRealm!.CreateError(ErrorType.TypeError, $"{DescribeCallee(frame)} is not a {kind}"));
            location = engine.GetCurrentLocation();
        }

        if (!HandleException(ref current, entry, engine, error, location, isFaultingFrame: true))
            throw new JsException(error, location);
    }

    /// <summary>The TypeError of a property of null or undefined, thrown by the running instruction without a .NET exception (see GetPrimitivePrototype).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue CreateNullishPropertyReadError(Frame frame, int name, JsValue target) => new(frame.Realm.Engine.CurrentRealm!.CreateError(ErrorType.TypeError, $"Cannot read properties of {target} (reading '{frame.Code.Keys[name]}')"));

    /// <summary>Describes the callee of the current call for the error messages (the source text of the call, e.g. "obj.method").</summary>
    private static string DescribeCallee(Frame frame)
    {
        var text = frame.Code.Source.Text;
        if (frame.Code.TryGetCallSite(frame.Pc, out var calleeStart, out var calleeEnd) && calleeStart >= 0 && calleeEnd <= text.Length && calleeStart < calleeEnd)
            return DescribeCallee(text.AsSpan(calleeStart, calleeEnd - calleeStart));

        var offset = frame.Code.GetSourceOffset(frame.Pc);
        if (offset < 0 || offset >= text.Length)
            return "expression";

        var end = offset;
        var depth = 0;
        while (end < text.Length)
        {
            var c = text[end];
            if (c is '(' or '`' && depth == 0)
                break;

            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth--;
            }
            else if (c is ';' or '\n' or '\r' or ',' or ')' or '{' or '}')
            {
                break;
            }

            end++;
        }

        var description = text[offset..end].Trim();
        if (description.StartsWith("new ", StringComparison.Ordinal))
        {
            description = description[4..].Trim();
        }

        return description.Length is > 0 and < 100 ? description : "expression";
    }

    /// <summary>The source text of a callee, with the arguments of the calls it contains replaced by "(...)" (e.g. "a.b(...).c").</summary>
    private static string DescribeCallee(ReadOnlySpan<char> callee)
    {
        var builder = new StringBuilder(callee.Length);
        for (var i = 0; i < callee.Length; i++)
        {
            var c = callee[i];
            // The arguments of a call (a parenthesized expression is kept)
            if (c == '(' && IsEndOfCallee(builder))
            {
                i = SkipBalanced(callee, i);
                builder.Append("(...)");
                continue;
            }

            if (c is '\r' or '\n' or '\t')
            {
                c = ' ';
            }

            builder.Append(c);
        }

        var description = builder.ToString().Trim();
        return description.Length is > 0 and < 100 ? description : "expression";

        static bool IsEndOfCallee(StringBuilder builder)
        {
            for (var i = builder.Length - 1; i >= 0; i--)
            {
                var c = builder[i];
                if (c == ' ')
                    continue;

                return c is ')' or ']' or '_' or '$' || char.IsAsciiLetterOrDigit(c) || c > '\u007F';
            }

            return false;
        }

        // The index of the parenthesis that closes the one at start (strings and templates are skipped)
        static int SkipBalanced(ReadOnlySpan<char> text, int start)
        {
            var depth = 0;
            for (var i = start; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '(':
                        depth++;
                        break;
                    case ')':
                        depth--;
                        if (depth == 0)
                            return i;

                        break;
                    case '\'' or '"' or '`':
                        var quote = text[i];
                        for (i++; i < text.Length && text[i] != quote; i++)
                        {
                            if (text[i] == '\\')
                            {
                                i++;
                            }
                        }

                        break;
                }
            }

            return text.Length - 1;
        }
    }

    /// <summary>Gets the argument list of a call with a spread argument (NewArgumentList).</summary>
    private static ArgumentList GetSpreadArguments(JsValue list) => (ArgumentList)list.Cell!;

    private static void AppendSpread(JsArray array, JsValue iterable)
    {
        // No code can run while the elements are read: they are appended at once
        if (IteratorOperations.IsPackedArrayIteration(iterable, out var source))
        {
            array.PushDenseElements(source, (int)source.Length);
            return;
        }

        var record = IteratorOperations.GetIterator(iterable);
        while (IteratorOperations.IteratorStepValue(record, out var value))
        {
            array.Push(value);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // super
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// super(...args) (https://tc39.es/ecma262/#sec-super-keyword-runtime-semantics-evaluation): the result is the new this.
    /// The super constructor (GetSuperConstructor) is read before the arguments are evaluated.
    /// </summary>
    private static JsValue SuperCall(Frame frame, int nextPc, JsValue superConstructor, JsValue newTarget, ReadOnlySpan<JsValue> arguments)
    {
        var constructor = GetSuperConstructor(superConstructor);
        var pc = frame.Pc;
        frame.Pc = nextPc;
        try
        {
            var result = constructor.Construct(arguments, newTarget.AsObject());
            frame.Pc = pc;
            return result;
        }
        catch (Exception) when (RestorePosition(frame, pc))
        {
            throw;
        }
    }

    private static JsObject GetSuperConstructor(JsValue superConstructor)
    {
        if (superConstructor.Cell is not JsObject { IsConstructor: true } constructor)
            return ThrowHelper.ThrowTypeError<JsObject>("Super constructor " + (superConstructor.IsNull ? "null" : "") + " of anonymous class is not a constructor");

        return constructor;
    }

    /// <summary>Binds the this value of a derived constructor to the result of super(...).</summary>
    private static void BindThis(Frame frame, JsValue value)
    {
        if (!frame.This.IsHole)
        {
            ThrowHelper.ThrowReferenceError("Super constructor may only be called once");
        }

        frame.This = value;
    }

    /// <summary>The prototype of the home object (super.x), or of the running function (super(...)).</summary>
    private static JsValue GetSuperBase(JsValue value) => value.AsObject().GetPrototypeOf() is { } prototype ? new JsValue(prototype) : JsValue.Null;

    /// <summary>The object on which super.x is looked up (the prototype of the home object): ToObject of the base of the reference.</summary>
    private static JsObject ToSuperBaseObject(JsValue superBase)
    {
        if (superBase.Cell is not JsObject baseObject)
            return ThrowHelper.ThrowTypeError<JsObject>("Cannot read properties of null (super)");

        return baseObject;
    }

    private static void SetSuper(JsObject superBase, in PropertyKey key, JsValue value, JsValue thisValue, bool strict)
    {
        if (!superBase.Set(key, value, thisValue) && strict)
        {
            ThrowHelper.ThrowTypeError($"Cannot assign to read only property '{key}' of object");
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Closures
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>InstantiateFunctionObject / InstantiateOrdinaryFunctionExpression and the other kinds of functions.</summary>
    private static JsValue CreateClosure(Frame frame, FunctionTemplate template)
    {
        return CreateClosure(frame.Realm, template, frame.Environment, frame.Script);
    }

    public static JsClosure CreateClosure(JsRealm realm, FunctionTemplate template, Environment environment, IScriptOrModule? script)
    {
        var intrinsics = realm.Intrinsics;
        var prototype = (template.Flags & (FunctionTemplateFlags.Async | FunctionTemplateFlags.Generator)) switch
        {
            FunctionTemplateFlags.Generator => intrinsics.GeneratorFunctionPrototype,
            FunctionTemplateFlags.Async => intrinsics.AsyncFunctionPrototype,
            FunctionTemplateFlags.Async | FunctionTemplateFlags.Generator => intrinsics.AsyncGeneratorFunctionPrototype,
            _ => intrinsics.FunctionPrototype,
        };

        // The environment of the name of a named function expression holds the function itself
        DeclarativeEnvironment? nameEnvironment = null;
        if (template.NameScope is { } nameScope)
        {
            nameEnvironment = new DeclarativeEnvironment(nameScope, environment);
            environment = nameEnvironment;
        }

        var closure = new JsClosure(realm, template, environment, prototype, script);
        nameEnvironment?.Slots[0] = closure;

        // SetFunctionLength, SetFunctionName, then the prototype property: the properties get their slots at once.
        // The prototype object is created when the property is first read (JsClosure.CreateLazySlotValue)
        var shapes = realm.Engine.ClosureShapes;
        var name = template.NameValue;
        closure.InitialName = name.ToString();
        if (template.IsGenerator)
        {
            closure.InitializeProperties(shapes.LengthNamePrototype, [template.Length, JsValue.FromJsString(name), default]);
        }
        else if ((template.Flags & FunctionTemplateFlags.Constructor) != 0 && !template.IsClassConstructor)
        {
            // MakeConstructor
            if (template.IsStrict)
            {
                closure.InitializeProperties(shapes.LengthNamePrototype, [template.Length, JsValue.FromJsString(name), default]);
            }
            else
            {
                // Non-strict functions have caller and arguments own properties, accessors that read the running frames:
                // an extension the spec allows, that the browsers implement
                closure.InitializeProperties(shapes.LengthNameLegacyPrototype, [template.Length, JsValue.FromJsString(name), new JsValue(intrinsics.FunctionArgumentsProperty), new JsValue(intrinsics.FunctionCallerProperty), default]);
            }
        }
        else
        {
            closure.InitializeProperties(shapes.LengthName, [template.Length, JsValue.FromJsString(name)]);
        }

        return closure;
    }

    private static void SetFunctionNameAtRuntime(JsObject function, JsValue name, int prefix)
    {
        var key = name.IsSymbol ? new PropertyKey(name.AsSymbol()) : JsOperations.ToPropertyKey(name);
        string? prefixText = prefix switch
        {
            1 => "get",
            2 => "set",
            _ => null,
        };

        if (function is JsFunction jsFunction)
        {
            // The name is defined once: SetFunctionName replaces the empty name of the anonymous function
            jsFunction.SetFunctionName(key, prefixText);
        }
    }

    /// <summary>Defines a method, a getter or a setter of an object literal or a class (DefineMethodProperty).</summary>
    private static void DefineMethod(JsObject target, in PropertyKey key, JsClosure function, int kind, bool enumerable)
    {
        function.HomeObject = target;
        var flags = enumerable ? PropertyFlags.Enumerable | PropertyFlags.Configurable : PropertyFlags.Configurable;
        PropertyDescriptor descriptor;
        switch (kind)
        {
            case 1:
                descriptor = new PropertyDescriptor { Get = function, Flags = flags, Fields = DescriptorFields.Get | DescriptorFields.Enumerable | DescriptorFields.Configurable };
                break;
            case 2:
                descriptor = new PropertyDescriptor { Set = function, Flags = flags, Fields = DescriptorFields.Set | DescriptorFields.Enumerable | DescriptorFields.Configurable };
                break;
            default:
                descriptor = PropertyDescriptor.Data(function, flags | PropertyFlags.Writable);
                break;
        }

        target.DefinePropertyOrThrow(key, descriptor);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Classes
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The first steps of ClassDefinitionEvaluation: the prototype and the constructor.</summary>
    private static (JsValue Constructor, JsValue Prototype) CreateClass(Frame frame, ClassTemplate template, JsValue superclass)
    {
        var realm = frame.Realm;
        var intrinsics = realm.Intrinsics;
        JsObject? protoParent;
        JsObject constructorParent;
        if (superclass.IsHole)
        {
            protoParent = intrinsics.ObjectPrototype;
            constructorParent = intrinsics.FunctionPrototype;
        }
        else if (superclass.IsNull)
        {
            protoParent = null;
            constructorParent = intrinsics.FunctionPrototype;
        }
        else
        {
            if (superclass.Cell is not JsObject { IsConstructor: true } superConstructor)
                throw ThrowHelper.CreateException(ErrorType.TypeError, "Class extends value " + JsOperations.DescribeForError(superclass) + " is not a constructor or null");

            var superPrototype = superConstructor.Get(new PropertyKey("prototype"));
            if (superPrototype.Cell is JsObject superPrototypeObject)
            {
                protoParent = superPrototypeObject;
            }
            else if (superPrototype.IsNull)
            {
                protoParent = null;
            }
            else
            {
                throw ThrowHelper.CreateException(ErrorType.TypeError, "Class extends value does not have valid prototype property " + JsOperations.DescribeForError(superPrototype));
            }

            constructorParent = superConstructor;
        }

        var prototype = new JsObject(protoParent);
        var constructorTemplate = template.Constructor!;
        var constructor = new JsClosure(realm, constructorTemplate, frame.Environment, constructorParent, frame.Script)
        {
            HomeObject = prototype,
            ClassDefinition = template,
        };

        constructor.SetFunctionLength(constructorTemplate.Length);
        constructor.SetFunctionName(template.Name);
        constructor.DefineBuiltIn("prototype", prototype, PropertyFlags.None);
        prototype.DefineBuiltIn("constructor", constructor);
        return (constructor, prototype);
    }

    /// <summary>Adds a private method (kind 0), getter (1) or setter (2) to the class: to the class itself when static, else to [[PrivateMethods]].</summary>
    private static void DefinePrivateMethod(JsClosure constructor, JsValue function, PrivateName name, int kind, bool isStatic)
    {
        var target = isStatic ? null : constructor.PrivateMethods ??= [];
        var record = kind switch
        {
            1 => new PrivateMethodRecord(name, PrivateElementKind.Accessor, default, function, default),
            2 => new PrivateMethodRecord(name, PrivateElementKind.Accessor, default, default, function),
            _ => new PrivateMethodRecord(name, PrivateElementKind.Method, function, default, default),
        };

        if (isStatic)
        {
            // A static getter and setter of the same name are one element of the class
            if (record.Kind == PrivateElementKind.Accessor && constructor.PrivateElements is { } staticElements && staticElements.Find(name) is var staticIndex && staticIndex >= 0)
            {
                staticElements.UpdateAccessor(staticIndex, record.Getter, record.Setter);
                return;
            }

            PrivateMethodOrAccessorAdd(constructor, record);
            return;
        }

        // A getter and a setter of the same name are one element
        var existing = target!.FindIndex(r => ReferenceEquals(r.Name, name));
        if (existing >= 0 && record.Kind == PrivateElementKind.Accessor)
        {
            var previous = target[existing];
            target[existing] = previous with
            {
                Getter = record.Getter.IsUndefined ? previous.Getter : record.Getter,
                Setter = record.Setter.IsUndefined ? previous.Setter : record.Setter,
            };

            return;
        }

        target.Add(record);
    }

    /// <summary>InitializeInstanceElements(O, constructor): the private methods, the initializers added by the decorators of the methods, then the fields.</summary>
    public static void InitializeInstanceElements(JsObject obj, JsClosure constructor)
    {
        if (constructor.PrivateMethods is { Count: > 0 } methods)
        {
            // Non-extensible Applies to Private (https://github.com/tc39/proposal-nonextensible-applies-to-private)
            if (!obj.IsExtensible())
            {
                ThrowHelper.ThrowTypeError("Cannot add private methods to a non-extensible object");
            }

            foreach (var method in methods)
            {
                PrivateMethodOrAccessorAdd(obj, method);
            }
        }

        if (constructor.Initializers is { } initializers)
        {
            foreach (var initializer in initializers)
            {
                initializer.AsObject().Call(obj, []);
            }
        }

        constructor.FieldInitializer?.Call(obj, []);
    }

    /// <summary>HostEnsureCanAddPrivateElement(O): the host rejects the private elements of some objects (see <see cref="JsHostObject.RejectsPrivateElements"/>).</summary>
    private static void HostEnsureCanAddPrivateElement(JsObject obj)
    {
        if ((obj.Flags & ObjectFlags.RejectsPrivateElements) != 0)
        {
            ThrowHelper.ThrowTypeError("Cannot add a private element to this object");
        }
    }

    private static void PrivateMethodOrAccessorAdd(JsObject obj, PrivateMethodRecord method)
    {
        HostEnsureCanAddPrivateElement(obj);
        var elements = obj.PrivateElements ??= new PrivateElementTable();
        var index = elements.Find(method.Name);
        if (index >= 0)
        {
            ThrowHelper.ThrowTypeError("Cannot initialize private methods of class twice on the same object");
        }

        if (method.Kind == PrivateElementKind.Method)
        {
            elements.AddMethod(method.Name, method.Method);
        }
        else
        {
            elements.AddAccessor(method.Name, method.Getter, method.Setter);
        }
    }

    private static void PrivateFieldAdd(JsObject obj, PrivateName name, JsValue value)
    {
        HostEnsureCanAddPrivateElement(obj);

        // Non-extensible Applies to Private (https://github.com/tc39/proposal-nonextensible-applies-to-private)
        if (!obj.IsOrdinaryExtensible && !obj.IsExtensible())
        {
            ThrowHelper.ThrowTypeError($"Cannot add {name} to a non-extensible object");
        }

        var elements = obj.PrivateElements ??= new PrivateElementTable();
        if (elements.Contains(name))
        {
            ThrowHelper.ThrowTypeError($"Cannot initialize {name} twice on the same object");
        }

        elements.AddField(name, value);
    }

    /// <summary>Gets a private name: from the top of the stack when the depth is negative (the caller pops it), else from an environment slot.</summary>
    private static PrivateName GetPrivateName(Frame frame, JsValue[] values, int sp, int depth, int slot)
    {
        if (depth < 0)
            return ((PrivateNameCell)values[sp - 1].Cell!).Name;

        return ((PrivateNameCell)GetEnvironment(frame.Environment, depth).Slots[slot].Cell!).Name;
    }

    /// <summary>PrivateGet(O, P)</summary>
    private static JsValue PrivateGet(JsValue value, PrivateName name)
    {
        if (value.Cell is JsObject { PrivateElements: { } fields } && fields.TryGetValue(name, out var fieldValue))
            return fieldValue;

        return PrivateGetCore(value, name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue PrivateGetCore(JsValue value, PrivateName name)
    {
        if (value.Cell is not JsObject obj || obj.PrivateElements is not { } elements || elements.Find(name) is var index && index < 0)
            return ThrowHelper.ThrowTypeError<JsValue>($"Cannot read private member {name} from an object whose class did not declare it");

        switch (elements.GetKind(index))
        {
            case PrivateElementKind.Field:
            case PrivateElementKind.Method:
                return elements.GetValue(index);
            default:
                var getter = elements.GetGetter(index);
                if (getter.IsUndefined)
                    return ThrowHelper.ThrowTypeError<JsValue>($"'{name}' was defined without a getter");

                return getter.AsObject().Call(value, []);
        }
    }

    /// <summary>PrivateSet(O, P, value)</summary>
    private static void PrivateSet(JsValue value, PrivateName name, JsValue newValue)
    {
        if (value.Cell is JsObject { PrivateElements: { } fields } && fields.TrySetField(name, newValue))
            return;

        PrivateSetCore(value, name, newValue);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrivateSetCore(JsValue value, PrivateName name, JsValue newValue)
    {
        if (value.Cell is not JsObject obj || obj.PrivateElements is not { } elements || elements.Find(name) is var index && index < 0)
        {
            ThrowHelper.ThrowTypeError($"Cannot write private member {name} to an object whose class did not declare it");
            return;
        }

        switch (elements.GetKind(index))
        {
            case PrivateElementKind.Field:
                elements.SetValue(index, newValue);
                break;
            case PrivateElementKind.Method:
                ThrowHelper.ThrowTypeError($"Private method {name} is not writable");
                break;
            default:
                var setter = elements.GetSetter(index);
                if (setter.IsUndefined)
                {
                    ThrowHelper.ThrowTypeError($"'{name}' was defined without a setter");
                }

                setter.AsObject().Call(value, [newValue]);
                break;
        }
    }
}

/// <summary>A private name stored in an environment slot.</summary>
internal sealed class PrivateNameCell(PrivateName name) : JsCell(JsValueKind.Undefined)
{
    public PrivateName Name { get; } = name;
}
