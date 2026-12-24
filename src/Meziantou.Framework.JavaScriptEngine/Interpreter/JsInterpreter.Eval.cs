using Meziantou.Framework.JavaScriptEngine.Compiler;
using Meziantou.Framework.JavaScriptEngine.Parsing;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

internal static partial class JsInterpreter
{
    /// <summary>A call whose callee is named eval: a direct eval when the callee is %eval% of the current realm.</summary>
    private static JsValue CallEval(Frame frame, JsValue function, JsValue thisValue, JsValue[] arguments, EvalContext context)
    {
        if (function.Cell is not JsObject { IsCallable: true } callable)
            return ThrowHelper.ThrowTypeError<JsValue>($"{DescribeCallee(frame)} is not a function");

        if (!ReferenceEquals(callable, frame.Realm.Intrinsics.Eval))
            return callable.Call(thisValue, arguments);

        if (arguments.Length == 0)
            return default;

        return PerformEval(frame.Realm, arguments[0], frame, context);
    }

    /// <summary>The indirect eval (a call of %eval% that is not a direct eval).</summary>
    public static JsValue IndirectEval(JsRealm realm, JsValue argument) => PerformEval(realm, argument, caller: null, context: null);

    /// <summary>PerformEval(x, strictCaller, direct) (https://tc39.es/ecma262/#sec-performeval).</summary>
    private static JsValue PerformEval(JsRealm realm, JsValue argument, Frame? caller, EvalContext? context)
    {
        var code = realm.Engine.HostGetCodeForEval(argument);
        if (code is null)
            return argument;

        realm.Engine.HostEnsureCanCompileStrings(realm, [], code, code, caller is not null ? JsCompilationType.DirectEval : JsCompilationType.IndirectEval, [], argument);
        var options = context is null
            ? ParserOptions.Script
            : new ParserOptions
            {
                IsStrict = context.IsStrict,
                AllowNewTarget = context.AllowNewTarget,
                AllowSuperProperty = context.AllowSuperProperty,
                AllowSuperCall = context.AllowSuperCall,
                InClassFieldInitializer = context.InClassFieldInitializer,
                PrivateNames = context.PrivateNames,
            };

        var source = new SourceText(code, GetEvalUrl(code)) { IsInstrumented = realm.Engine.Options.Debugger is not null };
        var template = ParseAndCompileEval(source, options, context);
        var environment = caller?.Environment ?? realm.GlobalEnvironment;
        var frame = new Frame(template, realm, environment, [])
        {
            Script = caller?.Script,
            This = caller?.This ?? realm.GlobalThis,
        };

        return RunWithDepth(realm.Engine, frame);
    }

    /// <summary>
    /// Evaluates code in a frame paused by the debugger, like a direct eval at the position of the frame: the code sees the
    /// bindings of the frame, its this, new.target and super. The code compiled for a debugger stores every binding in an
    /// environment (<see cref="Compiler.ScopeAnalyzer"/>), so the context of the eval is read from the environments. The
    /// host is not asked whether the code can be compiled: the debugger, not the script, runs it.
    /// </summary>
    public static JsValue EvaluateInFrame(Frame caller, string code)
    {
        var allowNewTarget = false;
        var allowSuperProperty = false;
        bool? allowSuperCall = null;
        var privateNames = new List<string>();
        for (var environment = caller.Environment; environment is not null; environment = environment.Outer)
        {
            if (environment is not DeclarativeEnvironment declarative)
                continue;

            for (var i = 0; i < declarative.Info.SlotCount; i++)
            {
                var name = declarative.Info.Names[i];
                switch (name)
                {
                    // The active function of the innermost function that has its own this: super() is allowed in a derived constructor
                    case "%func" when allowSuperCall is null:
                        allowSuperCall = declarative.Slots[i].Cell is JsClosure { IsDerivedConstructor: true };
                        break;
                    case "new.target":
                        allowNewTarget = true;
                        break;
                    case "%home":
                        allowSuperProperty = true;
                        break;
                    case ['#', ..] when declarative.Info.Kind == ScopeKind.Class:
                        privateNames.Add(name[1..]);
                        break;
                }
            }
        }

        var realm = caller.Realm;
        var context = new EvalContext(caller.IsStrict, allowNewTarget, allowSuperProperty, allowSuperCall ?? false, InClassFieldInitializer: false, [.. privateNames]);
        var options = new ParserOptions
        {
            IsStrict = context.IsStrict,
            AllowNewTarget = context.AllowNewTarget,
            AllowSuperProperty = context.AllowSuperProperty,
            AllowSuperCall = context.AllowSuperCall,
            PrivateNames = context.PrivateNames,
        };

        var source = new SourceText(code, GetEvalUrl(code)) { IsInstrumented = realm.Engine.Options.Debugger is not null };
        var template = ParseAndCompileEval(source, options, context);
        var frame = new Frame(template, realm, caller.Environment, [])
        {
            Script = caller.Script,
            This = caller.This,
        };

        return RunWithDepth(realm.Engine, frame);
    }

    /// <summary>
    /// PerformShadowRealmEval(sourceText, callerRealm, evalRealm) (https://tc39.es/proposal-shadowrealm/#sec-performshadowrealmeval):
    /// the code runs as an indirect eval of the ShadowRealm (its lexical declarations are local to the evaluation). A
    /// SyntaxError is thrown in the caller realm; an exception of the code becomes a TypeError of the caller realm.
    /// </summary>
    public static JsValue PerformShadowRealmEval(JsValue sourceText, JsRealm callerRealm, JsRealm evalRealm)
    {
        var engine = evalRealm.Engine;
        var code = sourceText.AsString();
        engine.HostEnsureCanCompileStrings(evalRealm, [], code, code, JsCompilationType.IndirectEval, [], sourceText);

        var source = new SourceText(code, GetEvalUrl(code)) { IsInstrumented = engine.Options.Debugger is not null };

        // The script goal: new.target, super() and super properties are early errors
        var template = ParseAndCompileEval(source, ParserOptions.Script, context: null);
        var frame = new Frame(template, evalRealm, evalRealm.GlobalEnvironment, [])
        {
            This = evalRealm.GlobalThis,
        };

        JsValue result;
        JsException? exception = null;
        try
        {
            result = RunWithDepth(engine, frame);
        }
        catch (JsException ex)
        {
            // The copy is thrown after the catch block (see JsWrappedFunction.Call)
            exception = ex;
            result = default;
        }

        if (exception is not null)
            throw JsWrappedFunction.CreateTypeErrorCopy(callerRealm, exception.Value);

        return JsWrappedFunction.GetWrappedValue(callerRealm, result);
    }

    /// <summary>Parses and compiles eval code (measured by the metrics of <see cref="JsEngineTelemetry"/>, without spans: eval can run in a loop).</summary>
    private static FunctionTemplate ParseAndCompileEval(SourceText source, ParserOptions options, EvalContext? context)
    {
        JsSyntaxErrorException error;
        try
        {
            return ParseAndCompileEvalCore(source, options, context);
        }
        catch (JsSyntaxErrorException ex)
        {
            error = ex;
        }

        throw CreateCompilationError(error);
    }

    /// <summary>
    /// The exception of a script that compiles invalid code (eval, new Function). Code nested too deeply for the stack is a
    /// RangeError, like in V8: the code can be short, when the script calls eval recursively.
    /// </summary>
    private static JsException CreateCompilationError(JsSyntaxErrorException error)
    {
        return error.Message.StartsWith(CompilerStack.NestedTooDeeplyMessage, StringComparison.Ordinal)
            ? ThrowHelper.CreateException(ErrorType.RangeError, "Maximum call stack size exceeded")
            : ThrowHelper.CreateException(ErrorType.SyntaxError, error.Message);
    }

    private static FunctionTemplate ParseAndCompileEvalCore(SourceText source, ParserOptions options, EvalContext? context)
    {
        var parse = JsEngineTelemetry.StartParse(JsCodeKind.Eval, traced: false);
        Ast.Program program;
        try
        {
            program = JsParser.ParseScript(source, options);
        }
        catch (Exception ex) when (parse.Fail(ex))
        {
            throw;
        }

        parse.Stop();

        var compile = JsEngineTelemetry.StartCompile(JsCodeKind.Eval, traced: false);
        FunctionTemplate template;
        try
        {
            template = CodeGenerator.CompileProgram(program, source, ProgramKind.Eval, program.IsStrict || (context?.IsStrict ?? false), context);
        }
        catch (Exception ex) when (compile.Fail(ex))
        {
            throw;
        }

        compile.Stop();
        return template;
    }

    /// <summary>The URL of eval code: the //# sourceURL= comment of the code, if any.</summary>
    private static string? GetEvalUrl(string code)
    {
        const string Marker = "//# sourceURL=";
        var index = code.LastIndexOf(Marker, StringComparison.Ordinal);
        if (index < 0)
            return null;

        var start = index + Marker.Length;
        var end = start;
        while (end < code.Length && !char.IsWhiteSpace(code[end]))
        {
            end++;
        }

        return end > start ? code[start..end] : null;
    }

    /// <summary>The steps of CreateDynamicFunction after the source text is assembled: parse, compile, create the function.</summary>
    public static JsObject CreateDynamicFunction(JsBuiltinFunction constructor, JsObject newTarget, DynamicFunctionKind kind, DynamicFunctionSource source, ReadOnlySpan<JsValue> arguments)
    {
        var realm = constructor.Realm;
        var parameterArguments = arguments.Length > 1 ? arguments[..^1].ToArray() : [];
        var bodyArgument = arguments.Length > 0 ? arguments[^1] : default;
        realm.Engine.HostEnsureCanCompileStrings(realm, source.ParameterStrings, source.Body, source.SourceText, JsCompilationType.Function, parameterArguments, bodyArgument);
        var isAsync = kind is DynamicFunctionKind.Async or DynamicFunctionKind.AsyncGenerator;
        var isGenerator = kind is DynamicFunctionKind.Generator or DynamicFunctionKind.AsyncGenerator;
        Ast.FunctionNode function;
        SourceText sourceText;
        FunctionTemplate template;
        JsSyntaxErrorException? error = null;
        try
        {
            var parse = JsEngineTelemetry.StartParse(JsCodeKind.Function, traced: false);
            try
            {
                (function, sourceText) = JsParser.ParseDynamicFunction(source.Parameters, source.Body, isAsync, isGenerator);
            }
            catch (Exception ex) when (parse.Fail(ex))
            {
                throw;
            }

            parse.Stop();
            sourceText.IsInstrumented = realm.Engine.Options.Debugger is not null;

            var compile = JsEngineTelemetry.StartCompile(JsCodeKind.Function, traced: false);
            try
            {
                template = CodeGenerator.CompileDynamicFunction(function, sourceText);
            }
            catch (Exception ex) when (compile.Fail(ex))
            {
                throw;
            }

            compile.Stop();
        }
        catch (JsSyntaxErrorException ex)
        {
            error = ex;
            template = null!;
        }

        if (error is not null)
            throw CreateCompilationError(error);

        var fallback = kind switch
        {
            DynamicFunctionKind.Generator => (Func<Intrinsics, JsObject>)(static intrinsics => intrinsics.GeneratorFunctionPrototype),
            DynamicFunctionKind.Async => static intrinsics => intrinsics.AsyncFunctionPrototype,
            DynamicFunctionKind.AsyncGenerator => static intrinsics => intrinsics.AsyncGeneratorFunctionPrototype,
            _ => static intrinsics => intrinsics.FunctionPrototype,
        };

        var prototype = ObjectOperations.GetPrototypeFromConstructor(newTarget, fallback);
        // OrdinaryFunctionCreate: the [[ScriptOrModule]] of the function is the active script or module (the code that
        // created it, not the code that calls it: import() resolves its specifiers from it)
        var closure = CreateClosure(realm, template, realm.GlobalEnvironment, realm.Engine.FindActiveScriptOrModule());
        closure.SetPrototypeDirect(prototype);
        return closure;
    }
}
