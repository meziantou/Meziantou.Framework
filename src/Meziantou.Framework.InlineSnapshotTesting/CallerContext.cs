using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meziantou.Framework.SnapshotTesting;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <param name="FilePath">The source file containing the call to update.</param>
/// <param name="LineNumber">The line of the method name of the call, as reported by <see cref="CallerLineNumberAttribute"/>.</param>
/// <param name="SequencePointLineNumber">The line of the statement containing the call, as reported by the PDB, or 0 when unknown.</param>
/// <param name="SequencePointColumnNumber">The 1-based column of the statement containing the call, as reported by the PDB, or 0 when unknown.</param>
/// <param name="MethodName">The name of the method decorated with <see cref="InlineSnapshotAssertionAttribute"/>.</param>
/// <param name="ParameterName">The name of the parameter holding the snapshot.</param>
/// <param name="ParameterIndex">The index of the parameter holding the snapshot in the method declaration.</param>
/// <param name="ParameterDefaultValue">The default value of the parameter holding the snapshot, which is the snapshot when the argument is omitted.</param>
/// <param name="IsExtensionMethod">Whether the method is an extension method, whose first parameter is the receiver when called with the extension syntax.</param>
/// <param name="DeclaringTypeName">The name of the type declaring the method.</param>
/// <param name="CallerMemberName">The name of the member, as written in source, containing the call to update, or null when it cannot be named.</param>
/// <param name="CallerTypeName">The name of the type declaring the member containing the call to update, as written in source, or null when it cannot be named.</param>
/// <param name="CallerParameterCount">The number of parameters of the member containing the call to update, or -1 when the call is in a lambda or a local function, whose parameters are not the ones of that member.</param>
/// <param name="AssemblyLocation">The assembly whose PDB describes how the source file was compiled.</param>
/// <param name="CompiledFilePath">The path of the source file as the compiler recorded it in the PDB, before it is mapped to a file of the disk.</param>
internal readonly record struct CallerContext(
    FullPath FilePath,
    int LineNumber,
    int SequencePointLineNumber,
    int SequencePointColumnNumber,
    string MethodName,
    string ParameterName,
    int ParameterIndex,
    string? ParameterDefaultValue,
    bool IsExtensionMethod,
    string? DeclaringTypeName,
    string? CallerMemberName,
    string? CallerTypeName,
    int CallerParameterCount,
    string? AssemblyLocation,
    string? CompiledFilePath)
{
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static CallerContext Get(InlineSnapshotSettings settings, string? filePath, int lineNumber)
    {
        var callerFilePath = CallerContextUtilities.ResolveSourceFilePath(filePath, fallbackToOriginalPath: true);
        if (FindCall(new StackTrace(fNeedFileInfo: true), callerFilePath, lineNumber) is not { } call)
        {
            throw new InlineSnapshotException($"""
                Cannot find the call to update: no method of the call stack is decorated with [{nameof(InlineSnapshotAssertionAttribute)}].
                The attribute marks the method that receives the snapshot, so that the call to this method can be found and updated in the source code.
                The JIT may have inlined the method. Build the project in Debug configuration, or mark the method with [MethodImpl(MethodImplOptions.NoInlining)].
                """);
        }

        // A helper that does not forward [CallerFilePath] and [CallerLineNumber] reports its own location, which is
        // the call it makes inside its body rather than the call to update.
        var callerFrame = call.CallerFrame;
        if (call.Location is CallLocation.Match && callerFrame.GetMethod() is { } helperMethod && IsInlineSnapshotAssertion(helperMethod))
        {
            helperMethod = CallerContextUtilities.ResolveActualMethod(helperMethod);
            throw new InlineSnapshotException($"""
                The location of the snapshot points inside '{helperMethod.DeclaringType?.FullName}.{helperMethod.Name}' instead of its caller.
                Add [CallerFilePath] and [CallerLineNumber] parameters to this method and forward them to the validation method it calls.
                """);
        }

        var attributedMethod = call.Method;
        var methodName = attributedMethod.Name;
        if (CallerContextUtilities.TryParseLocalFunctionName(methodName, out var localFunctionName))
        {
            methodName = localFunctionName;
        }

        var parameterName = call.Attribute.ParameterName;
        var parameters = attributedMethod.GetParameters();
        var parameterIndex = Array.FindIndex(parameters, parameter => parameter.Name == parameterName);

        // Falling through with an unknown index would let the file editor pick an unrelated argument.
        if (parameterIndex < 0)
            throw new InlineSnapshotException($"""
                '{attributedMethod.DeclaringType?.FullName}.{attributedMethod.Name}' is decorated with [{nameof(InlineSnapshotAssertionAttribute)}("{parameterName}")], but the method has no parameter named '{parameterName}'.
                Pass the name of the parameter that receives the snapshot to the attribute. The parameters of the method are: {string.Join(", ", parameters.Select(parameter => parameter.Name))}.
                """);

        var parameterDefaultValue = parameters[parameterIndex].HasDefaultValue ? parameters[parameterIndex].DefaultValue as string : null;

        var pdbFileName = callerFrame.GetFileName();
        var stackTraceFilePath = CallerContextUtilities.ResolveSourceFilePath(pdbFileName, fallbackToOriginalPath: true);
        var pdbLine = callerFrame.GetFileLineNumber();

        if (settings.ValidateSourceFilePathUsingPdbInfoWhenAvailable && stackTraceFilePath is not null && callerFilePath is not null && stackTraceFilePath != callerFilePath)
        {
            throw new InlineSnapshotException($"""
                Cannot tell which file to update: the file of the call reported by [CallerFilePath] differs from the one of the call stack (read from the PDB).
                  - From [CallerFilePath]: {filePath}
                  - From the call stack:   {pdbFileName}
                This may happen when the project is built in Release configuration, where the compiler and the JIT optimize the code.
                Build the project in Debug configuration, or, if the file from [CallerFilePath] is the one to update, disable this check with {nameof(InlineSnapshotSettings)}.{nameof(InlineSnapshotSettings.ValidateSourceFilePathUsingPdbInfoWhenAvailable)} = false.
                """);
        }

        if (settings.ValidateLineNumberUsingPdbInfoWhenAvailable && pdbLine != 0 && pdbLine != lineNumber)
        {
            throw new InlineSnapshotException($""""
                Cannot tell which line to update in '{filePath}': the line of the call reported by [CallerLineNumber] differs from the one of the call stack (read from the PDB).
                  - From [CallerLineNumber]: {lineNumber}
                  - From the call stack:     {pdbLine}
                This may happen when the call spans several lines, as the call stack gives the line where the statement starts, or when the project is built in Release configuration, where the compiler and the JIT optimize the code.
                Build the project in Debug configuration, or, if the line from [CallerLineNumber] is the one to update, disable this check with {nameof(InlineSnapshotSettings)}.{nameof(InlineSnapshotSettings.ValidateLineNumberUsingPdbInfoWhenAvailable)} = false.
                """");
        }

        var resolvedFilePath = callerFilePath ?? stackTraceFilePath;
        if (resolvedFilePath is null)
            throw new InlineSnapshotException("""
                Cannot find the source file to update: the call has no [CallerFilePath] value, and the call stack has no file information.
                The call stack has file information only when the PDB of the test assembly is available, either next to the assembly or embedded in it (<DebugType>portable</DebugType> or <DebugType>embedded</DebugType>).
                """);

        // The PDB backs both the language-version filtering and the preprocessor symbols used to parse the file,
        // so the location must be captured whatever the allowed string formats are.
        string? assemblyLocation;
        int sequencePointLine;
        int sequencePointColumn;
        if (pdbFileName is not null)
        {
            assemblyLocation = callerFrame.GetMethod()?.DeclaringType?.Assembly.Location;
            sequencePointLine = pdbLine;
            sequencePointColumn = callerFrame.GetFileColumnNumber();
        }
        else
        {
            // The caller frame has no source information, typically because an async helper resumed after an await on
            // a thread-pool thread: the frame above it belongs to the runtime, not to the code calling the helper.
            // The PDB that describes the file is the one of an assembly that calls the helper.
            assemblyLocation = FindAssemblyLocation(attributedMethod.Module.Assembly, filePath);
            sequencePointLine = 0;
            sequencePointColumn = 0;
        }

        return new CallerContext(
            resolvedFilePath.Value,
            lineNumber,
            sequencePointLine,
            sequencePointColumn,
            methodName,
            parameterName,
            parameterIndex,
            parameterDefaultValue,
            attributedMethod.IsDefined(typeof(ExtensionAttribute), inherit: false),
            attributedMethod.DeclaringType?.Name,
            GetSourceMemberName(callerFrame.GetMethod()),
            GetSourceTypeName(callerFrame.GetMethod()),
            GetSourceParameterCount(callerFrame.GetMethod()),
            string.IsNullOrEmpty(assemblyLocation) ? null : assemblyLocation,
            filePath ?? pdbFileName);
    }

    /// <summary>
    /// Finds the call whose snapshot must be updated: the call to a decorated method made at the reported location. The
    /// decorated methods it calls forward this location. The search starts from the newest frame, as an older decorated
    /// method may run a callback that validates its own snapshot.
    /// </summary>
    private static AssertionCall? FindCall(StackTrace stackTrace, FullPath? filePath, int lineNumber)
    {
        var methods = new MethodBase?[stackTrace.FrameCount];
        var calls = new List<AssertionCall>();
        AssertionCall? callInsideHelper = null;
        for (var i = 0; i < stackTrace.FrameCount; i++)
        {
            if (stackTrace.GetFrame(i)?.GetMethod() is not { } method)
                continue;

            method = CallerContextUtilities.ResolveActualMethod(method);
            methods[i] = method;
            if (method.GetCustomAttribute<InlineSnapshotAssertionAttribute>() is not { } attribute || stackTrace.GetFrame(i + 1) is not { } callerFrame)
                continue;

            var call = new AssertionCall(i, method, attribute, callerFrame, GetCallLocation(callerFrame, filePath, lineNumber));

            // The location is in the body of a helper. The helper does not forward the location of its caller, unless both are
            // on the same line.
            if (callInsideHelper is not null)
                return call.Location is CallLocation.Match ? call : callInsideHelper;

            if (call.Location is CallLocation.Match)
            {
                if (!IsInlineSnapshotAssertion(callerFrame.GetMethod()))
                    return call;

                callInsideHelper = call;
            }

            calls.Add(call);
        }

        if (callInsideHelper is not null)
            return callInsideHelper;

        // The location of the calls is not always known, for instance without a PDB or when an async method resumes after an
        // await. Use the oldest of these calls that the frames in between do not separate from the newest one.
        var candidates = calls.FindAll(call => call.Location is CallLocation.Unknown);
        if (candidates.Count == 0)
        {
            candidates = calls;
        }

        AssertionCall? result = null;
        foreach (var candidate in candidates)
        {
            if (result is not null && candidate.Method != result.Method && methods[(result.FrameIndex + 1)..candidate.FrameIndex].Any(method => method is not null && IsCallback(method, candidate.Method)))
                break;

            result = candidate;
        }

        return result;
    }

    private static bool IsInlineSnapshotAssertion(MethodBase? method) => method is not null && CallerContextUtilities.ResolveActualMethod(method).IsDefined(typeof(InlineSnapshotAssertionAttribute), inherit: false);

    /// <summary>
    /// Reports whether a method runs independently of an older method of the call stack: a lambda that another member
    /// declares, or the infrastructure that resumes the async methods.
    /// </summary>
    private static bool IsCallback(MethodBase method, MethodBase olderMethod)
    {
        // The builders of the async methods run them synchronously until the first await
        if (method.Name is not "Start" && method.DeclaringType?.Namespace is "System.Runtime.CompilerServices" or "System.Threading" or "System.Threading.Tasks")
            return true;

        return method.Name.Contains(">b__", StringComparison.Ordinal) && GetDeclaringMemberName(method.Name) != GetDeclaringMemberName(olderMethod.Name);

        // Lambdas and local functions are named after the member declaring them, for example "<Test>b__0_0"
        static string GetDeclaringMemberName(string name)
        {
            var end = name.StartsWith('<', StringComparison.Ordinal) ? name.LastIndexOf('>', StringComparison.Ordinal) : -1;
            return end > 0 ? name[1..end] : name;
        }
    }

    /// <summary>Compares the statement a frame is running with the reported location of the call.</summary>
    private static CallLocation GetCallLocation(StackFrame frame, FullPath? filePath, int lineNumber)
    {
        var startLine = frame.GetFileLineNumber();
        if (filePath is null || startLine == 0 || CallerContextUtilities.ResolveSourceFilePath(frame.GetFileName(), fallbackToOriginalPath: true) is not { } frameFilePath)
            return CallLocation.Unknown;

        if (frameFilePath != filePath)
            return CallLocation.Mismatch;

        if (startLine == lineNumber)
            return CallLocation.Match;

        // The line of a frame is approximate when the JIT optimizes the code, so another line does not exclude the call
        var otherLine = IsOptimized(frame) ? CallLocation.Unknown : CallLocation.Mismatch;
        if (startLine > lineNumber)
            return otherLine;

        // The frame gives the line where the statement starts, and the caller information the line of the method name
        if (frame.GetMethod() is not { } method || PdbInformation.GetStatementEndLine(method, startLine, frame.GetFileColumnNumber()) is not { } endLine)
            return CallLocation.Unknown;

        return lineNumber <= endLine ? CallLocation.Match : otherLine;

        static bool IsOptimized(StackFrame frame) => frame.GetMethod()?.Module.Assembly.GetCustomAttribute<DebuggableAttribute>() is not { IsJITOptimizerDisabled: true };
    }

    /// <summary>
    /// Returns the location of the assembly that was compiled with a source file: the one of the helper when it is compiled
    /// with the code calling it, or a loaded assembly that references it.
    /// </summary>
    internal static string? FindAssemblyLocation(Assembly helperAssembly, string? filePath)
    {
        if (filePath is null || ContainsFile(helperAssembly, filePath))
            return helperAssembly.Location;

        var helperAssemblyName = helperAssembly.GetName().Name;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && Array.Exists(assembly.GetReferencedAssemblies(), reference => reference.Name == helperAssemblyName) && ContainsFile(assembly, filePath))
                return assembly.Location;
        }

        return helperAssembly.Location;

        static bool ContainsFile(Assembly assembly, string filePath) => assembly.Location is { Length: > 0 } location && PdbInformation.Get(location).DocumentHashes.ContainsKey(filePath);
    }

    /// <summary>
    /// Returns the name of the member as written in source. Lambdas, local functions and state machines are compiled
    /// to members named after the member declaring them (for example <c>&lt;Test&gt;b__0_0</c>). Constructors and
    /// top-level statements have no name to look for.
    /// </summary>
    internal static string? GetSourceMemberName(MethodBase? method)
    {
        if (method is null)
            return null;

        method = CallerContextUtilities.ResolveActualMethod(method);
        var name = method.Name;
        if (name.StartsWith('<', StringComparison.Ordinal))
        {
            var end = name.IndexOf('>', StringComparison.Ordinal);
            if (end <= 1)
                return null;

            name = name[1..end];
        }

        // An explicit interface implementation is named after the interface, for example "System.IDisposable.Dispose"
        if (name is not (".ctor" or ".cctor"))
        {
            var dot = name.LastIndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                name = name[(dot + 1)..];
            }
        }

        return name is ".ctor" or ".cctor" or "Main" || name.Contains('<', StringComparison.Ordinal) || name.Contains('$', StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// Returns the name of the type declaring the member as written in source. Lambdas, local functions and state machines
    /// are compiled to nested types (for example <c>&lt;&gt;c__DisplayClass0_0</c>) of the type declaring the member.
    /// </summary>
    internal static string? GetSourceTypeName(MethodBase? method)
    {
        if (method is null)
            return null;

        method = CallerContextUtilities.ResolveActualMethod(method);
        for (var type = method.DeclaringType; type is not null; type = type.DeclaringType)
        {
            var name = type.Name;

            // Compiler-generated types, and file-local types whose name is mangled
            if (name.StartsWith('<', StringComparison.Ordinal))
                continue;

            var arity = name.IndexOf('`', StringComparison.Ordinal);
            return arity >= 0 ? name[..arity] : name;
        }

        return null;
    }

    /// <summary>
    /// Returns the number of parameters of the member as written in source, or -1 when the method is a lambda or a local
    /// function, whose parameters are not the ones of the member declaring it.
    /// </summary>
    internal static int GetSourceParameterCount(MethodBase? method)
    {
        if (method is null)
            return -1;

        method = CallerContextUtilities.ResolveActualMethod(method);
        if (method.Name.StartsWith('<', StringComparison.Ordinal))
            return -1;

        return method.GetParameters().Length;
    }

    public string[]? GetCompilationDefines() => PdbInformation.Get(AssemblyLocation).Defines;

    public CSharpStringFormats FilterFormats(CSharpStringFormats formats)
    {
        if (!formats.HasFlag(CSharpStringFormats.DetermineFeatureFromPdb))
            return formats;

        var languageVersion = PdbInformation.Get(AssemblyLocation).LanguageVersion;
        if (languageVersion is not null && languageVersion.Major < 11)
        {
            formats &= ~(CSharpStringFormats.LeftAlignedRaw | CSharpStringFormats.Raw);
        }

        return formats;
    }

    /// <summary>
    /// Returns the hash of the source file when it was compiled, or <see langword="null"/> when the PDB does not contain it.
    /// </summary>
    public string? GetCompiledFileHash() => CompiledFilePath is null ? null : PdbInformation.Get(AssemblyLocation).DocumentHashes.GetValueOrDefault(CompiledFilePath);

    /// <param name="FrameIndex">The index of the frame of the method in the call stack.</param>
    /// <param name="Method">The decorated method.</param>
    /// <param name="Attribute">The attribute of the method.</param>
    /// <param name="CallerFrame">The frame that calls the method.</param>
    /// <param name="Location">Whether the call is at the location reported by the caller information.</param>
    private sealed record AssertionCall(int FrameIndex, MethodBase Method, InlineSnapshotAssertionAttribute Attribute, StackFrame CallerFrame, CallLocation Location);

    private enum CallLocation
    {
        /// <summary>The debug information does not tell where the call is.</summary>
        Unknown,

        /// <summary>The call is at the reported location.</summary>
        Match,

        /// <summary>The call is somewhere else.</summary>
        Mismatch,
    }
}
