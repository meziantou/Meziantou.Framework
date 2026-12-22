namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// The names that hide the ones of the global namespace at a place of the generated files. The files have no using directive, so the first identifier of
/// a reference must be found in the global namespace. The compiler searches it in the type parameters, the nested types, then in each enclosing namespace,
/// so the reference must start with <c>global::</c> when one of them declares the same name.
/// </summary>
internal sealed class CSharpNameScope
{
    private readonly CSharpNameTable _names;
    private readonly CSharpNameScope? _parent;
    private readonly string _namespace;
    private readonly HashSet<string> _typeParameters = new(StringComparer.Ordinal);
    private readonly HashSet<(string Name, int Arity)> _types = [];
    private readonly HashSet<string> _members = new(StringComparer.Ordinal);

    private CSharpNameScope(CSharpNameTable names, CSharpNameScope? parent, string @namespace)
    {
        _names = names;
        _parent = parent;
        _namespace = @namespace;
    }

    public static CSharpNameScope CreateNamespaceScope(CSharpNameTable names, string @namespace) => new(names, parent: null, @namespace);

    public CSharpNameScope CreateTypeScope(PublicApiType type)
    {
        var result = CreateTypeParameterScope(type.GenericParameters);
        var visitedTypes = new HashSet<PublicApiType>();
        for (var current = type; current is not null && visitedTypes.Add(current); current = (current.BaseType as PublicApiNamedTypeReference) is { } baseType ? type.Assembly.FindType(baseType.FullName) : null)
        {
            foreach (var nestedType in current.NestedTypes)
            {
                result._types.Add((nestedType.Name, nestedType.GenericParameters.Length));
            }

            foreach (var member in current.Members)
            {
                result._members.Add(member.Name);
            }
        }

        return result;
    }

    public CSharpNameScope CreateTypeParameterScope(IEnumerable<PublicApiGenericParameter> genericParameters)
    {
        var result = new CSharpNameScope(_names, this, _namespace);
        foreach (var genericParameter in genericParameters)
        {
            result._typeParameters.Add(genericParameter.Name);
        }

        return result;
    }

    /// <param name="name">The first identifier of a reference: a segment of a namespace, or a type of the global namespace.</param>
    /// <param name="arity">The number of type arguments that follow the identifier.</param>
    /// <param name="isExpression">Whether the reference is part of an expression, such as the value of a constant, where the members of the type are also in scope.</param>
    public bool IsHidden(string name, int arity, bool isExpression)
    {
        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._types.Contains((name, arity)) || (arity == 0 && scope._typeParameters.Contains(name)) || (isExpression && scope._members.Contains(name)))
                return true;
        }

        return _names.IsHidden(_namespace, name, arity);
    }
}
