using System.Runtime.CompilerServices;

namespace Meziantou.Framework.CodeDom;

/// <summary>Base class for all code objects in the CodeDOM tree.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.CodeDom.Tests/CSharpCodeGeneratorTests.cs" ref:region="CodeObject_Example" ref:dedent="true">
/// var unit = new CompilationUnit();
/// var ns = unit.AddNamespace("MyNamespace");
/// var cls = ns.AddType(new ClassDeclaration("MyClass"));
///
/// // Code objects form a tree
/// Assert.Same(ns, cls.Parent);
/// Assert.Same(unit, ns.Parent);
/// </code>
/// </example>
public abstract class CodeObject
{
    /// <summary>Gets a dictionary for storing custom data associated with this code object.</summary>
    public IDictionary<string, object?> Data { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Sets custom data on this code object.</summary>
    /// <param name="key">The data key.</param>
    /// <param name="value">The data value.</param>
    public void SetData(string key, object? value)
    {
        Data[key] = value;
    }

    /// <summary>Gets or sets the parent code object in the CodeDOM tree.</summary>
    public CodeObject? Parent
    {
        get;
        internal set
        {
            field = value;
            OnParentChanged();
        }
    }

    /// <summary>
    /// Gets or sets the collection that contains this object. The parent of an item is the parent of its collection, which is
    /// <see langword="null"/> until the collection is attached, so <see cref="Parent"/> is not enough to know that the object is used.
    /// </summary>
    internal CodeObject? ContainingCollection { get; set; }

    private protected virtual void OnParentChanged()
    {
    }

    /// <summary>Throws when <paramref name="value"/> already has a place in a tree, or in a collection that is not attached yet.</summary>
    internal static void ThrowIfHasParent(CodeObject value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value.Parent is not null || value.ContainingCollection is not null)
            throw new ArgumentException("Object already has a parent.", paramName);
    }

    protected void SetParent<T>(ref T? field, T? value)
        where T : CodeObject
    {
        SetParent(this, ref field, value);
    }

    protected static void SetParent<T>(CodeObject parent, ref T? field, T? value) where T : CodeObject
    {
        ArgumentNullException.ThrowIfNull(parent);

        if (ReferenceEquals(field, value))
            return;

        // Validate the new value first, so the current value is still attached when the new one is rejected
        if (value is not null)
        {
            ThrowIfHasOtherParent(parent, value);
        }

        field?.Parent = null; // Detach previous value
        value?.Parent = parent;
        field = value;
    }

    protected T SetParent<T>(T? value) where T : CodeObject
    {
        return SetParent(this, value);
    }

    protected static T SetParent<T>(CodeObject parent, T? value) where T : CodeObject
    {
        ArgumentNullException.ThrowIfNull(parent);

        ArgumentNullException.ThrowIfNull(value);
        ThrowIfHasOtherParent(parent, value);

        value.Parent = parent;
        return value;
    }

    private static void ThrowIfHasOtherParent(CodeObject parent, CodeObject value)
    {
        if (value.ContainingCollection is not null || (value.Parent is not null && value.Parent != parent))
            throw new ArgumentException("Object already has a parent.", nameof(value));
    }

    /// <summary>Returns the C# code of this object, or the name of its type when the generator does not support it.</summary>
    public override string ToString()
    {
        try
        {
            return ToCsharpString();
        }
        catch (NotSupportedException)
        {
            return base.ToString() ?? "";
        }
    }

    /// <summary>Converts this code object to C# code.</summary>
    /// <returns>The generated C# code.</returns>
    public string ToCsharpString()
    {
        var generator = new CSharpCodeGenerator();
        return generator.Write(this);
    }
}
