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

    /// <summary>
    /// Gets or sets whether <see cref="Parent"/> holds this object, for the objects that are not in a <see cref="ContainingCollection"/>.
    /// The parent is not enough to know it: a collection can be created with its parent, then assigned to a property of this parent.
    /// </summary>
    private bool IsHeldByParent { get; set; }

    private protected virtual void OnParentChanged()
    {
    }

    /// <summary>Attaches an object that <see cref="ThrowIfCannotContain"/> accepts, and that is not in a <see cref="ContainingCollection"/>.</summary>
    private protected void Hold(CodeObject value)
    {
        value.Parent = this;
        value.IsHeldByParent = true;
    }

    private protected static void Release(CodeObject value)
    {
        value.Parent = null;
        value.IsHeldByParent = false;
    }

    /// <summary>
    /// Throws when <paramref name="value"/> already has a place in a tree, or in a collection that is not attached yet, and when it
    /// is this object or one of its ancestors.
    /// </summary>
    private protected void ThrowIfCannotContain(CodeObject value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value.Parent is not null || value.ContainingCollection is not null)
            throw new ArgumentException("Object already has a parent.", paramName);

        ThrowIfSelfOrAncestor(value, paramName);
    }

    private void ThrowIfSelfOrAncestor(CodeObject value, string? paramName)
    {
        // The collections are also ancestors: the items of a collection that has no parent yet have no parent
        for (var current = this; current is not null; current = current.ContainingCollection ?? current.Parent)
        {
            if (ReferenceEquals(current, value))
                throw new ArgumentException("An object cannot contain itself or one of its ancestors.", paramName);
        }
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
            if (value.IsHeldByParent)
                throw new ArgumentException("Object already has a parent.", nameof(value));

            ThrowIfHasOtherParent(parent, value);
        }

        if (field is not null)
        {
            Release(field);
        }

        if (value is not null)
        {
            parent.Hold(value);
        }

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

        // The current value of the property is unknown, so it can be this value
        ThrowIfHasOtherParent(parent, value);

        parent.Hold(value);
        return value;
    }

    private static void ThrowIfHasOtherParent(CodeObject parent, CodeObject value)
    {
        if (value.ContainingCollection is not null || (value.Parent is not null && value.Parent != parent))
            throw new ArgumentException("Object already has a parent.", nameof(value));

        parent.ThrowIfSelfOrAncestor(value, nameof(value));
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
