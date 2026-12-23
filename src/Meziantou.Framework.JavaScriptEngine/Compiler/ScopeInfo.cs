namespace Meziantou.Framework.JavaScriptEngine.Compiler;

/// <summary>The runtime description of a declarative environment: its slots and the names of its bindings (for the lookups by name of eval and with).</summary>
internal sealed class ScopeInfo(ScopeKind kind, string?[] names, ScopeSlotFlags[] flags, bool isVarScope, bool isParameterVarScope = false, bool isFunctionLexicalScope = false)
{
    // The scopes with few bindings are searched linearly, as in Scope
    private const int IndexThreshold = 8;

    // Created on first use, and shared by the threads (read-only once created)
    private Dictionary<string, int>? _index;

    public ScopeKind Kind { get; } = kind;

    /// <summary>Gets the name of each slot (null for the hidden slots).</summary>
    public string?[] Names { get; } = names;

    public ScopeSlotFlags[] Flags { get; } = flags;

    public int SlotCount => Names.Length;

    /// <summary>Gets whether the environment is a variable environment (sloppy eval code adds its vars to it).</summary>
    public bool IsVarScope { get; } = isVarScope;

    /// <summary>Gets whether the environment is the parameter scope of a function whose parameters have expressions, used as the variable environment of the eval code of the parameters: the vars of the eval code cannot redeclare its bindings.</summary>
    public bool IsParameterVarScope { get; } = isParameterVarScope;

    /// <summary>Gets whether the environment holds the lexical declarations of the top level of a function body (a debugger shows them with the parameters and the vars).</summary>
    public bool IsFunctionLexicalScope { get; } = isFunctionLexicalScope;

    /// <summary>Gets the slot of the binding of a name (the first declared one), or -1.</summary>
    public int IndexOf(string name)
    {
        if (Names.Length > IndexThreshold)
        {
            var index = Volatile.Read(ref _index) ?? CreateIndex();
            return index.GetValueOrDefault(name, -1);
        }

        for (var i = 0; i < Names.Length; i++)
        {
            if (string.Equals(Names[i], name, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private Dictionary<string, int> CreateIndex()
    {
        var index = new Dictionary<string, int>(Names.Length, StringComparer.Ordinal);
        for (var i = 0; i < Names.Length; i++)
        {
            if (Names[i] is { } name)
            {
                index.TryAdd(name, i);
            }
        }

        return Interlocked.CompareExchange(ref _index, index, comparand: null) ?? index;
    }
}
