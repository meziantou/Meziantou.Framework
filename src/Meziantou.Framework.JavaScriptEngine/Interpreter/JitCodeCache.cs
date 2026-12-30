using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The inputs of <see cref="JitCompiler"/>: the members of a <see cref="FunctionTemplate"/> the compiled code depends on.
/// The compiler reads nothing else (no engine, realm, option, flag or debugger state: it gets only this key), the IL
/// it emits references no object (the constants, the keys, the objects, the inline caches and the flags are read from
/// <see cref="Frame.Code"/> when the code runs), and the compiled method has no target: two templates with equal keys
/// get the same code.
/// </summary>
/// <remarks>The arrays are the ones of the template: they are not modified once the template is built.</remarks>
internal sealed class JitCodeKey : IEquatable<JitCodeKey>
{
    private readonly int _hashCode;

    public JitCodeKey(FunctionTemplate template, bool keepsValuesInFrame = false)
        : this(template.Code, template.RegisterCount, template.MaxStack, template.Handlers, template.Name, keepsValuesInFrame)
    {
    }

    public JitCodeKey(int[] code, int registerCount, int maxStack, ExceptionHandler[] handlers, string name, bool keepsValuesInFrame = false)
    {
        Code = code;
        RegisterCount = registerCount;
        MaxStack = maxStack;
        Handlers = handlers;
        Name = name;
        KeepsValuesInFrame = keepsValuesInFrame;

        var hash = new HashCode();
        hash.Add(registerCount);
        hash.Add(maxStack);
        hash.Add(name, StringComparer.Ordinal);
        hash.Add(keepsValuesInFrame);
        hash.Add(handlers.Length);
        foreach (var handler in handlers)
        {
            hash.Add(handler);
        }

        hash.Add(code.Length);
        foreach (var value in code)
        {
            hash.Add(value);
        }

        _hashCode = hash.ToHashCode();
    }

    /// <summary>Gets the bytecode: the instructions and their operands (the indexes of the constants, the keys, the objects and the inline caches, the registers, the jump targets...).</summary>
    public int[] Code { get; }

    public int RegisterCount { get; }

    public int MaxStack { get; }

    /// <summary>Gets the exception handlers (their targets are entry points of the compiled code).</summary>
    public ExceptionHandler[] Handlers { get; }

    /// <summary>Gets the name of the function (the name of the <see cref="System.Reflection.Emit.DynamicMethod"/>, in the .NET stack traces).</summary>
    public string Name { get; }

    /// <summary>
    /// Gets whether the loops with calls keep their values in the frame: the function often leaves its compiled code for the
    /// interpreter (<see cref="FunctionTemplate.CountJitCodeExit"/>).
    /// </summary>
    public bool KeepsValuesInFrame { get; }

    public bool Equals([NotNullWhen(true)] JitCodeKey? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        return other is not null
            && _hashCode == other._hashCode
            && RegisterCount == other.RegisterCount
            && MaxStack == other.MaxStack
            && KeepsValuesInFrame == other.KeepsValuesInFrame
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && Code.AsSpan().SequenceEqual(other.Code)
            && Handlers.AsSpan().SequenceEqual(other.Handlers);
    }

    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as JitCodeKey);

    public override int GetHashCode() => _hashCode;
}

/// <summary>
/// The code compiled by <see cref="JitCompiler"/>, shared by the templates whose bytecode is the same
/// (<see cref="JitCodeKey"/>): the scripts that differ only by their constants, such as the scripts run by eval in a
/// loop, are compiled once. It keeps the most recently used entries (a small number: the code of the other functions
/// is kept by their templates), and it is shared by the engines of all the threads.
/// </summary>
internal sealed class JitCodeCache
{
    /// <summary>The number of entries of <see cref="Shared"/>.</summary>
    public const int DefaultCapacity = 64;

    private readonly Lock _lock = new();
    private readonly Dictionary<JitCodeKey, LinkedListNode<Entry>> _entries;

    // The entries, the most recently used first
    private readonly LinkedList<Entry> _recentlyUsed = new();
    private readonly int _capacity;

    public JitCodeCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _entries = new Dictionary<JitCodeKey, LinkedListNode<Entry>>(capacity);
    }

    /// <summary>Gets the cache of the process.</summary>
    public static JitCodeCache Shared { get; } = new(DefaultCapacity);

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Gets the compiled code of the bytecode of a function, compiling it when no function with the same key was compiled
    /// recently; null when the code cannot be compiled. Two threads can compile the same code at the same time: the first
    /// one is kept.
    /// </summary>
    /// <param name="template">The function.</param>
    /// <param name="isLeaf">Whether the code runs from the start of the function to its return (<see cref="JitCompiler.Compile"/>).</param>
    /// <param name="keepsValuesInFrame">See <see cref="JitCodeKey.KeepsValuesInFrame"/>.</param>
    public JitCode? GetOrCompile(FunctionTemplate template, out bool isLeaf, bool keepsValuesInFrame = false)
    {
        isLeaf = false;
        if (!JitCompiler.CanCompile(template))
            return null;

        var key = new JitCodeKey(template, keepsValuesInFrame);
        lock (_lock)
        {
            if (TryGet(key, out var cached, out isLeaf))
                return cached;
        }

        var code = JitCompiler.Compile(key, out var isLeafCode);
        lock (_lock)
        {
            if (TryGet(key, out var cached, out isLeaf))
                return cached;

            LinkedListNode<Entry> node;
            if (_entries.Count >= _capacity)
            {
                // The least recently used entry is evicted (its node is reused)
                node = _recentlyUsed.Last!;
                _recentlyUsed.RemoveLast();
                _entries.Remove(node.Value.Key);
                node.Value = new Entry(key, code, isLeafCode);
            }
            else
            {
                node = new LinkedListNode<Entry>(new Entry(key, code, isLeafCode));
            }

            _recentlyUsed.AddFirst(node);
            _entries.Add(key, node);
        }

        isLeaf = isLeafCode;
        return code;
    }

    private bool TryGet(JitCodeKey key, out JitCode? code, out bool isLeaf)
    {
        if (_entries.TryGetValue(key, out var node))
        {
            if (node != _recentlyUsed.First)
            {
                _recentlyUsed.Remove(node);
                _recentlyUsed.AddFirst(node);
            }

            code = node.Value.Code;
            isLeaf = node.Value.IsLeaf;
            return true;
        }

        code = null;
        isLeaf = false;
        return false;
    }

    private readonly record struct Entry(JitCodeKey Key, JitCode? Code, bool IsLeaf);
}
