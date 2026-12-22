namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>The namespaces and the top-level types that the generated files declare or refer to.</summary>
internal sealed class CSharpNameTable
{
    private readonly HashSet<string> _namespaces = new(StringComparer.Ordinal);
    private readonly HashSet<(string Namespace, string Name, int Arity)> _types = [];

    public CSharpNameTable(PublicApiAssembly assembly)
    {
        foreach (var type in assembly.Types)
        {
            AddType(type.Namespace, type.MetadataName);
            AddReferences(type);
        }
    }

    /// <summary>Gets a value indicating whether an identifier used in a namespace is found before the global namespace is searched.</summary>
    public bool IsHidden(string @namespace, string name, int arity)
    {
        if (@namespace.Length == 0)
            return false;

        // The name is not ambiguous when it is only the last segment of the namespace, but the references have always been qualified in this case
        if (arity == 0 && @namespace.AsSpan(@namespace.LastIndexOf('.', StringComparison.Ordinal) + 1).SequenceEqual(name))
            return true;

        var current = @namespace;
        while (true)
        {
            if ((arity == 0 && _namespaces.Contains(current + "." + name)) || _types.Contains((current, name, arity)))
                return true;

            var separatorIndex = current.LastIndexOf('.', StringComparison.Ordinal);
            if (separatorIndex < 0)
                return false;

            current = current[..separatorIndex];
        }
    }

    private void AddType(string @namespace, string metadataName)
    {
        if (_types.Add((@namespace, MetadataNameHelper.RemoveGenericArity(metadataName), MetadataNameHelper.GetGenericArity(metadataName))))
        {
            for (var current = @namespace; current.Length > 0 && _namespaces.Add(current);)
            {
                current = current[..Math.Max(0, current.LastIndexOf('.', StringComparison.Ordinal))];
            }
        }
    }

    private void AddReferences(PublicApiType type)
    {
        AddReference(type.BaseType);
        AddReferences(type.Interfaces);
        AddReferences(type.UnionCaseTypes);
        AddReferences(type.GenericParameters);
        AddMemberReferences(type.DelegateInvokeMethod);
        foreach (var member in type.Members)
        {
            AddMemberReferences(member);
        }

        foreach (var block in type.ExtensionBlocks)
        {
            AddReference(block.Receiver.Type);
            AddReferences(block.GenericParameters);
        }

        foreach (var nestedType in type.NestedTypes)
        {
            AddReferences(nestedType);
        }
    }

    private void AddMemberReferences(PublicApiMember? member)
    {
        switch (member)
        {
            case PublicApiField field:
                AddReference(field.Type);
                break;

            case PublicApiProperty property:
                AddReference(property.Type);
                AddReferences(property.Parameters.Select(static parameter => parameter.Type));
                break;

            case PublicApiEvent @event:
                AddReference(@event.Type);
                break;

            case PublicApiMethod method:
                AddReference(method.ReturnType);
                AddReferences(method.Parameters.Select(static parameter => parameter.Type));
                AddReferences(method.GenericParameters);
                break;
        }
    }

    private void AddReferences(IEnumerable<PublicApiGenericParameter> genericParameters)
    {
        foreach (var genericParameter in genericParameters)
        {
            AddReferences(genericParameter.ConstraintTypes);
        }
    }

    private void AddReferences(IEnumerable<PublicApiTypeReference> types)
    {
        foreach (var type in types)
        {
            AddReference(type);
        }
    }

    private void AddReference(PublicApiTypeReference? type)
    {
        switch (type)
        {
            case PublicApiArrayTypeReference array:
                AddReference(array.ElementType);
                break;

            case PublicApiPointerTypeReference pointer:
                AddReference(pointer.ElementType);
                break;

            case PublicApiFunctionPointerTypeReference functionPointer:
                AddReference(functionPointer.ReturnType);
                AddReferences(functionPointer.Parameters.Select(static parameter => parameter.Type));
                break;

            case PublicApiNamedTypeReference named:
                AddReferences(named.GetAllTypeArguments());
                while (named.ContainingType is not null)
                {
                    named = named.ContainingType;
                }

                AddType(named.Namespace, named.MetadataName);
                break;
        }
    }
}
