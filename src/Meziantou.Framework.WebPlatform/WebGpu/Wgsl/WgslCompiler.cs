#pragma warning disable MA0048 // File name must match type name: the compiler and its result
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>A compiled WGSL module: the checked syntax tree and the messages of the compilation.</summary>
internal sealed class WgslModule
{
    public WgslModule(WgslDiagnostics diagnostics, WgslTranslationUnit? unit)
    {
        Diagnostics = diagnostics;
        Unit = diagnostics.HasErrors ? null : unit;
    }

    public WgslDiagnostics Diagnostics { get; }

    /// <summary>The checked module, or null when the compilation failed.</summary>
    public WgslTranslationUnit? Unit { get; }

    public bool Success => Unit is not null;

    public IReadOnlyList<WgslMessage> Messages => Diagnostics.Messages;

    /// <summary>Finds an entry point by name and stage; with a null name, the single entry point of the stage.</summary>
    public WgslFunctionDeclaration? FindEntryPoint(string? name, WgslShaderStage stage)
    {
        if (Unit is null)
            return null;

        WgslFunctionDeclaration? result = null;
        foreach (var declaration in Unit.Declarations)
        {
            if (declaration is not WgslFunctionDeclaration { Stage: { } functionStage } function || functionStage != stage)
                continue;

            if (name is not null)
            {
                if (function.Name == name)
                    return function;

                continue;
            }

            if (result is not null)
                return null;

            result = function;
        }

        return result;
    }
}

/// <summary>Compiles WGSL source code (https://gpuweb.github.io/gpuweb/wgsl/).</summary>
internal static class WgslCompiler
{
    public static WgslModule Compile(string source, WgslCompileOptions options)
    {
        var diagnostics = new WgslDiagnostics(source);
        WgslTranslationUnit? unit = null;
        try
        {
            unit = WgslParser.Parse(source, diagnostics);
            WgslChecker.Check(unit, diagnostics, options);
        }
        catch (WgslCompileException)
        {
            // The error is in the diagnostics
        }
        catch (InsufficientExecutionStackException)
        {
            // A browser application cannot continue the recursion on another stack
            diagnostics.Error(0, 0, "the shader is too complex");
        }

        return new WgslModule(diagnostics, unit);
    }
}
