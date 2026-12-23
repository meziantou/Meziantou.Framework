using System.Runtime.InteropServices;

namespace Meziantou.Framework.CodeDom;

/// <summary>Represents a reference to a type, including support for generics, arrays, and nullable annotations.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.CodeDom.Tests/TypeReferenceTests.cs" ref:region="TypeReference_Example" ref:dedent="true">
/// var stringType = new TypeReference(typeof(string));
/// var listOfInt = new TypeReference(typeof(List&lt;&gt;)).MakeGeneric(new TypeReference(typeof(int)));
/// var intArray = new TypeReference(typeof(int)).MakeArray(1);
///
/// Assert.Equal("System.String", stringType.ClrFullTypeName);
/// Assert.Equal("System.Collections.Generic.List&lt;System.Int32&gt;", listOfInt.ClrFullTypeName);
/// Assert.Equal("System.Int32[]", intArray.ClrFullTypeName);
/// </code>
/// </example>
public class TypeReference
{
    private TypeParameter? _typeParameter;
    private TypeDeclaration? _typeDeclaration;
    private string? _typeName;

    // The number of type parameters of each type of _typeName, from the outermost declaring type to the type itself
    private int[]? _arities;

    // The type arguments of all the types of the name, those of the outermost declaring type first, as Type.GetGenericArguments does
    private List<TypeReference>? _parameters;

    // The nullable annotation of the type without its suffixes
    private NullableAnnotation _nullable;

    // The arrays and the pointers made from the type, from the innermost to the outermost: int[] then [,] is an array of rank 2 of int[]
    private List<TypeSuffix>? _suffixes;

    private TypeReference()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TypeReference"/> class from a type declaration.</summary>
    /// <param name="typeDeclaration">The type declaration to reference.</param>
    public TypeReference(TypeDeclaration typeDeclaration)
    {
        _typeDeclaration = typeDeclaration ?? throw new ArgumentNullException(nameof(typeDeclaration));
    }

    /// <summary>Initializes a new instance of the <see cref="TypeReference"/> class from a type parameter.</summary>
    /// <param name="typeParameter">The type parameter to reference.</param>
    public TypeReference(TypeParameter typeParameter)
    {
        _typeParameter = typeParameter ?? throw new ArgumentNullException(nameof(typeParameter));
    }

    /// <summary>Initializes a new instance of the <see cref="TypeReference"/> class from a type name.</summary>
    /// <param name="typeName">The fully qualified type name.</param>
    public TypeReference(string typeName)
    {
        _typeName = typeName;
    }

    /// <summary>Initializes a new instance of the <see cref="TypeReference"/> class from a reflection type.</summary>
    /// <param name="type">The reflection type to reference.</param>
    /// <exception cref="ArgumentException"><paramref name="type"/> is or contains a type that C# code cannot name or that is not supported: a by-ref type, a function pointer or an array whose lower bound is not 0.</exception>
    public TypeReference(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        while (type.HasElementType)
        {
            if (type.IsByRef)
                throw new ArgumentException($"The by-ref type '{type}' is not supported. Use the element type, and set the direction of the argument or the 'ref' modifier.", nameof(type));

            if (type.IsVariableBoundArray && type.GetArrayRank() == 1)
                throw new ArgumentException($"The type '{type}' has no name in C#.", nameof(type));

            _suffixes ??= [];
            _suffixes.Insert(0, new TypeSuffix(type.IsArray ? type.GetArrayRank() : 0, NullableAnnotation.NotSet));
            type = type.GetElementType()!;
        }

        if (type.IsFunctionPointer)
            throw new ArgumentException($"The function pointer '{type}' is not supported.", nameof(type));

        if (type.IsGenericParameter)
        {
            _typeParameter = new TypeParameter(type.Name);
            return;
        }

        var names = new List<string>();
        var arities = new List<int>();
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            // The type parameters of a nested type start with the ones of its declaring type
            var arity = current.GetGenericArguments().Length - (current.DeclaringType?.GetGenericArguments().Length ?? 0);
            var name = current.Name;
            var arityIndex = arity > 0 ? name.LastIndexOf('`', StringComparison.Ordinal) : -1;
            names.Insert(0, arityIndex > 0 ? name[..arityIndex] : name);
            arities.Insert(0, arity);
        }

        var fullName = string.Join('+', names);
        _typeName = string.IsNullOrEmpty(type.Namespace) ? fullName : type.Namespace + '.' + fullName;
        _arities = [.. arities];

        // Empty for a generic type definition
        foreach (var typeArgument in type.GenericTypeArguments)
        {
            Parameters.Add(new TypeReference(typeArgument));
        }
    }

    /// <summary>Gets a value indicating whether this type reference represents an array.</summary>
    public bool IsArray => ArrayRank > 0;

    /// <summary>Gets or sets the array rank (0 for non-arrays, 1 for single-dimension arrays, etc.). For an array of arrays, this is the rank of the outer array.</summary>
    /// <remarks>Setting the rank of a type that is not an array makes an array of this type, and setting it to 0 replaces an array with its element type.</remarks>
    public int ArrayRank
    {
        get => _suffixes is [.., var suffix] ? suffix.ArrayRank : 0;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);

            if (IsArray)
            {
                if (value == 0)
                {
                    _suffixes!.RemoveAt(_suffixes.Count - 1);
                }
                else
                {
                    _suffixes![^1] = _suffixes[^1] with { ArrayRank = value };
                }
            }
            else if (value > 0)
            {
                _suffixes ??= [];
                _suffixes.Add(new TypeSuffix(value, NullableAnnotation.NotSet));
            }
        }
    }

    /// <summary>Gets or sets the nullable annotation for this type reference. For an array, this is the annotation of the array, not the one of its elements.</summary>
    public NullableAnnotation Nullable
    {
        get => _suffixes is [.., var suffix] ? suffix.Nullable : _nullable;
        set
        {
            if (_suffixes is { Count: > 0 })
            {
                _suffixes[^1] = _suffixes[^1] with { Nullable = value };
            }
            else
            {
                _nullable = value;
            }
        }
    }

    /// <summary>Gets the list of generic type arguments for this type reference. For a type nested in a generic type, the list starts with the type arguments of the declaring type.</summary>
    public IList<TypeReference> Parameters => _parameters ??= [.. GetDefaultTypeArguments()];

    /// <summary>Gets a value indicating whether this type reference represents a pointer.</summary>
    internal bool IsPointer => _suffixes is [.., { ArrayRank: 0 }];

    internal bool IsTypeParameter => _typeParameter is not null;

    /// <summary>Gets the fully qualified name of the referenced type.</summary>
    public string? TypeName
    {
        get
        {
            if (_typeParameter is not null)
                return _typeParameter.Name;

            if (_typeDeclaration is not null)
                return string.Join('+', GetNameParts().Select(part => part.Name));

            return _typeName;
        }
    }

    internal string ClrFullTypeNameWithoutArray
    {
        get
        {
            var sb = new StringBuilder();
            AppendClrFullTypeNameWithoutSuffixes(sb);
            return sb.ToString();
        }
    }

    /// <summary>Gets the full CLR type name including generic parameters and array notation.</summary>
    /// <remarks>As in the names of reflection, the ranks of an array of arrays start with the innermost array: the name of the C# type <c>int[,][]</c> is <c>System.Int32[][,]</c>.</remarks>
    public string ClrFullTypeName
    {
        get
        {
            var sb = new StringBuilder();
            AppendClrFullTypeNameWithoutSuffixes(sb);
            foreach (var suffix in _suffixes ?? [])
            {
                if (suffix.ArrayRank == 0)
                {
                    sb.Append('*');
                }
                else
                {
                    sb.Append('[').Append(',', suffix.ArrayRank - 1).Append(']');
                }
            }

            return sb.ToString();
        }
    }

    private void AppendClrFullTypeNameWithoutSuffixes(StringBuilder sb)
    {
        var first = true;
        foreach (var part in GetNameParts())
        {
            if (!first)
            {
                sb.Append('+');
            }

            sb.Append(part.Name);
            if (part.TypeArguments.Count != 0)
            {
                sb.Append('<').AppendJoin(", ", part.TypeArguments.Select(argument => argument.ClrFullTypeName)).Append('>');
            }

            first = false;
        }
    }

    /// <summary>Gets the type arguments, without creating the list of <see cref="Parameters"/>, so they follow the changes of the type declaration.</summary>
    internal IReadOnlyList<TypeReference> GetTypeArguments() => _parameters ?? GetDefaultTypeArguments();

    /// <summary>Gets the type arguments when none is set: a reference to a generic type declaration uses its type parameters.</summary>
    private List<TypeReference> GetDefaultTypeArguments()
    {
        return GetDeclarationChain(_typeDeclaration).SelectMany(GetDefaultTypeArguments).ToList();
    }

    private static List<TypeReference> GetDefaultTypeArguments(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration is IParametrableType parametrableType)
            return parametrableType.Parameters.Select(parameter => new TypeReference(parameter)).ToList();

        return [];
    }

    /// <summary>Gets a type declaration and the ones that contain it, starting with the outermost one.</summary>
    private static List<TypeDeclaration> GetDeclarationChain(TypeDeclaration? typeDeclaration)
    {
        var result = new List<TypeDeclaration>();
        for (var current = typeDeclaration; current is not null; current = current.AnscestorOfType<TypeDeclaration>())
        {
            result.Insert(0, current);
        }

        return result;
    }

    /// <summary>Gets the name of the type and the names of its declaring types, starting with the outermost one, with the type arguments of each one. The first name includes the namespace.</summary>
    internal IReadOnlyList<TypeNamePart> GetNameParts()
    {
        if (_typeParameter is not null)
            return [new TypeNamePart(_typeParameter.Name, 0, [])];

        var declarations = GetDeclarationChain(_typeDeclaration);
        string?[] names;
        int[] arities;
        if (_typeDeclaration is not null)
        {
            names = [.. declarations.Select(declaration => declaration.Name)];
            arities = [.. declarations.Select(declaration => declaration is IParametrableType parametrableType ? parametrableType.Parameters.Count : 0)];

            var ns = _typeDeclaration.Namespace;
            if (!string.IsNullOrEmpty(ns))
            {
                names[0] = ns + '.' + names[0];
            }
        }
        else
        {
            names = _typeName?.Split('+') ?? new string?[1];
            arities = _arities?.Length == names.Length ? _arities : new int[names.Length];
        }

        var typeArguments = GetTypeArguments();
        var result = new TypeNamePart[names.Length];
        if (typeArguments.Count == arities.Sum())
        {
            var index = 0;
            for (var i = 0; i < names.Length; i++)
            {
                result[i] = new TypeNamePart(names[i], arities[i], [.. typeArguments.Skip(index).Take(arities[i])]);
                index += arities[i];
            }

            return result;
        }

        // The type arguments of the declaring types are not set. A type nested in a generic declaration is referenced from
        // the declaration most of the time, so use its type parameters.
        var useDefaultTypeArguments = _typeDeclaration is not null && typeArguments.Count == arities[^1];
        for (var i = 0; i < names.Length; i++)
        {
            if (i == names.Length - 1 && typeArguments.Count > 0)
            {
                result[i] = new TypeNamePart(names[i], typeArguments.Count, typeArguments);
            }
            else if (useDefaultTypeArguments)
            {
                result[i] = new TypeNamePart(names[i], arities[i], GetDefaultTypeArguments(declarations[i]));
            }
            else
            {
                // An open generic type, such as Dictionary<,>
                result[i] = new TypeNamePart(names[i], typeArguments.Count == 0 ? arities[i] : 0, []);
            }
        }

        return result;
    }

    /// <summary>Gets the type of the elements of an array, or the type a pointer points to.</summary>
    internal TypeReference GetElementType()
    {
        var type = Clone();
        type._suffixes!.RemoveAt(type._suffixes.Count - 1);
        return type;
    }

    /// <summary>
    /// Removes the outer arrays that are not nullable, and adds their ranks to <paramref name="ranks"/>. C# writes the ranks of
    /// nested arrays from the outermost to the innermost, after the type of the elements of the innermost one:
    /// <c>int[,][]</c> is an array of rank 2 of <c>int[]</c>. A nullable annotation ends the list: <c>int[]?[,]</c> is an array
    /// of rank 2 of <c>int[]?</c>.
    /// </summary>
    internal TypeReference RemoveArrays(List<int> ranks)
    {
        var type = this;
        while (type.IsArray && type.Nullable != NullableAnnotation.Nullable)
        {
            ranks.Add(type.ArrayRank);
            type = type.GetElementType();
        }

        return type;
    }

    /// <summary>Creates a shallow copy of this type reference.</summary>
    /// <returns>A new <see cref="TypeReference"/> instance with the same values.</returns>
    public TypeReference Clone()
    {
        var clone = new TypeReference
        {
            _typeName = _typeName,
            _typeDeclaration = _typeDeclaration,
            _typeParameter = _typeParameter,
            _arities = _arities,
            _nullable = _nullable,
        };

        if (_parameters is not null)
        {
            clone._parameters = [.. _parameters];
        }

        if (_suffixes is not null)
        {
            clone._suffixes = [.. _suffixes];
        }

        return clone;
    }

    /// <summary>Creates a generic type reference with the specified type arguments.</summary>
    /// <param name="typeArguments">The type arguments for the generic type. For a type nested in a generic type, start with the type arguments of the declaring type.</param>
    /// <returns>A new generic <see cref="TypeReference"/> instance.</returns>
    public TypeReference MakeGeneric(params TypeReference[] typeArguments)
    {
        var type = Clone();
        type.Parameters.Clear();
        foreach (var arg in typeArguments)
        {
            type.Parameters.Add(arg);
        }

        return type;
    }

    /// <summary>Creates an array type reference with the specified rank. On an array, this creates an array of arrays.</summary>
    /// <param name="rank">The array rank (1 for single-dimension, 2 for two-dimensional, etc.).</param>
    /// <returns>A new array <see cref="TypeReference"/> instance.</returns>
    public TypeReference MakeArray(int rank)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1);

        var type = Clone();
        type._suffixes ??= [];
        type._suffixes.Add(new TypeSuffix(rank, NullableAnnotation.NotSet));
        return type;
    }

    /// <summary>Creates a nullable type reference with the specified nullable annotation. On an array, the annotation applies to the array: annotate the type before calling <see cref="MakeArray(int)"/> to make its elements nullable.</summary>
    /// <param name="value">The nullable annotation to apply.</param>
    /// <returns>A new nullable <see cref="TypeReference"/> instance.</returns>
    public TypeReference MakeNullable(NullableAnnotation value = NullableAnnotation.Nullable)
    {
        var type = Clone();
        type.Nullable = value;
        return type;
    }

    public static implicit operator TypeReference(TypeDeclaration typeDeclaration) => new(typeDeclaration);

    public static implicit operator TypeReference(Type type) => new(type);

    public static implicit operator TypeReference(TypeParameter type) => new(type);

    /// <summary>An array of the preceding type, or a pointer to it when <paramref name="ArrayRank"/> is 0.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TypeSuffix(int ArrayRank, NullableAnnotation Nullable);

    /// <summary>A part of the name of a nested type.</summary>
    /// <param name="Name">The name of the type, with its namespace for the outermost type.</param>
    /// <param name="Arity">The number of type parameters.</param>
    /// <param name="TypeArguments">The type arguments, or an empty list for a type that is not generic or an open generic type.</param>
    internal sealed record TypeNamePart(string? Name, int Arity, IReadOnlyList<TypeReference> TypeArguments);
}
