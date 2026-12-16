using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine.Compiler;

/// <summary>The declarations of a script, for GlobalDeclarationInstantiation.</summary>
internal sealed record GlobalDeclarations((string Name, bool IsConstant)[] LexicalNames, string[] VarNames, string[] FunctionNames, string[] AnnexBFunctionNames);

/// <summary>The declarations of sloppy eval code, for EvalDeclarationInstantiation.</summary>
internal sealed record EvalDeclarations(string[] VarNames, string[] FunctionNames, string[] AnnexBFunctionNames);

/// <summary>The context of a direct eval call: what the code of the eval may use.</summary>
internal sealed record EvalContext(bool IsStrict, bool AllowNewTarget, bool AllowSuperProperty, bool AllowSuperCall, bool InClassFieldInitializer, string[] PrivateNames);

/// <summary>The literal texts of a template literal (<see cref="OpCode.TemplateConcat"/>): the cooked strings before, between and after the substitutions.</summary>
internal sealed class TemplateParts(JsString[] strings)
{
    public JsString[] Strings { get; } = strings;
}

/// <summary>A template literal of a tagged template: its template object is created once per realm.</summary>
internal sealed class TemplateSite(string?[] cooked, string[] raw)
{
    private System.Runtime.CompilerServices.ConditionalWeakTable<JsRealm, JsArray>? _templateObjects;

    public string?[] Cooked { get; } = cooked;

    public string[] Raw { get; } = raw;

    /// <summary>
    /// Gets the template objects of the site by realm (the entries of the site in the [[TemplateMap]] of the realms). They are
    /// keyed by realm: the compiled code is shared by the realms and outlives them (in a cache of prepared scripts), and a
    /// template object references its realm, so a table of the realm keyed by the sites would keep the realm alive as long as
    /// the site. The table is created on first use: most sites are never evaluated.
    /// </summary>
    public System.Runtime.CompilerServices.ConditionalWeakTable<JsRealm, JsArray> TemplateObjects => LazyInitializer.EnsureInitialized(ref _templateObjects);
}

/// <summary>
/// A regular expression literal: each evaluation creates an object, and the site keeps the compiled pattern for the next
/// ones (the code may run on several threads: the program is immutable and is published by one write).
/// </summary>
internal sealed class RegExpLiteralSite(string pattern, string flags)
{
    public string Pattern { get; } = pattern;

    public string Flags { get; } = flags;

    /// <summary>Gets the parsed <see cref="Flags"/>; they are valid when <see cref="Program"/> is set.</summary>
    public RegExpFlags ParsedFlags { get; } = RegExpFlagsExtensions.TryParse(flags, out var parsed) ? parsed : default;

    /// <summary>Gets or sets the compiled pattern: null until an evaluation succeeds.</summary>
    public RegExpProgram? Program { get; set; }
}

/// <summary>The compile-time description of a class: its constructor and its source text.</summary>
internal sealed record ClassTemplate(string Name, FunctionTemplate Constructor, bool HasHeritage, SourceText Source, int SourceStart, int SourceEnd);

/// <summary>The compiled code of a module: the instantiation of its functions, its body and the slots of its environment.</summary>
internal sealed record CompiledModule(FunctionTemplate Initialization, FunctionTemplate Body, ScopeInfo Environment, bool HasTopLevelAwait);
