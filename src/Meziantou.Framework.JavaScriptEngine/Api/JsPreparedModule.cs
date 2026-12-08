using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.JavaScriptEngine.Compiler;
using Meziantou.Framework.JavaScriptEngine.Modules;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A parsed and compiled module. It is immutable: <see cref="JsRealm.CreateModule(JsPreparedModule, object?)"/> creates
/// module records from it in several realms and engines, on several threads (e.g. the modules of a test harness, parsed
/// once for all the pages). The functions of the module are compiled once, whichever engine calls them first, and the
/// functions compiled to .NET code by an engine run compiled in the others.
/// </summary>
public sealed class JsPreparedModule
{
    private JsPreparedModule(SourceText source, CompiledModule code, SourceTextModuleEntries entries)
    {
        Source = source;
        Code = code;
        Entries = entries;
    }

    internal SourceText Source { get; }

    internal CompiledModule Code { get; }

    internal SourceTextModuleEntries Entries { get; }

    /// <summary>Gets the URL (or the file name) of the module.</summary>
    public string? Url => Source.Url;

    /// <summary>Parses and compiles a module.</summary>
    /// <param name="code">The source text.</param>
    /// <param name="url">The URL (or the file name) of the module, used in the stack traces and the error locations.</param>
    /// <param name="lineOffset">The number of lines before the code in its document (e.g. an inline module script of an HTML document).</param>
    /// <param name="columnOffset">The column of the code in the first line of its document (0-based).</param>
    /// <exception cref="JsSyntaxErrorException">The module is not valid.</exception>
    public static JsPreparedModule Parse(string code, string? url = null, int lineOffset = 0, int columnOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Compile(new SourceText(code, url, lineOffset, columnOffset) { IsShared = true });
    }

    /// <summary>Parses and compiles a module; returns false and the syntax error when the module is not valid.</summary>
    /// <param name="code">The source text.</param>
    /// <param name="url">The URL (or the file name) of the module, used in the stack traces and the error locations.</param>
    /// <param name="lineOffset">The number of lines before the code in its document (e.g. an inline module script of an HTML document).</param>
    /// <param name="columnOffset">The column of the code in the first line of its document (0-based).</param>
    /// <param name="module">The compiled module, when the module is valid.</param>
    /// <param name="error">The syntax error, when the module is not valid.</param>
    public static bool TryParse(string code, string? url, int lineOffset, int columnOffset, [NotNullWhen(true)] out JsPreparedModule? module, [NotNullWhen(false)] out JsSyntaxErrorException? error)
    {
        try
        {
            module = Parse(code, url, lineOffset, columnOffset);
            error = null;
            return true;
        }
        catch (JsSyntaxErrorException ex)
        {
            module = null;
            error = ex;
            return false;
        }
    }

    /// <summary>Parses and compiles the source text of a module, traced by the <c>js.parse</c> and <c>js.compile</c> spans.</summary>
    /// <exception cref="JsSyntaxErrorException">The module is not valid.</exception>
    internal static JsPreparedModule Compile(SourceText source)
    {
        var parse = JsEngineTelemetry.StartParse(JsCodeKind.Module, traced: true, source.Url, source.Text.Length);
        Ast.Program program;
        try
        {
            program = Parsing.JsParser.ParseModule(source);
        }
        catch (Exception ex) when (parse.Fail(ex))
        {
            throw;
        }

        parse.Stop();

        var compile = JsEngineTelemetry.StartCompile(JsCodeKind.Module, traced: true, source.Url, source.Text.Length);
        CompiledModule code;
        try
        {
            code = CodeGenerator.CompileModule(program, source);
        }
        catch (Exception ex) when (compile.Fail(ex))
        {
            throw;
        }

        compile.Stop();
        return new JsPreparedModule(source, code, SourceTextModuleEntries.Collect(program));
    }
}
