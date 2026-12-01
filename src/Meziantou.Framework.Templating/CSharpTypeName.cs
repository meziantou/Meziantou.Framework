using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Templating;

/// <summary>Writes the C# syntax of the types used by the generated code.</summary>
internal static class CSharpTypeName
{
    /// <summary>Gets the fully qualified C# syntax of a type, starting with <c>global::</c>.</summary>
    /// <exception cref="TemplateException">The type is an open generic type, which is not a valid type of parameter.</exception>
    public static string Get(Type type)
    {
        if (type.ContainsGenericParameters)
            throw new TemplateException($"Type '{type}' cannot be used in a template because its generic arguments are not specified.");

        var builder = new StringBuilder();
        Append(builder, type);
        return builder.ToString();
    }

    private static void Append(StringBuilder builder, Type type)
    {
        if (type.IsPointer)
        {
            Append(builder, type.GetElementType()!);
            builder.Append('*');
            return;
        }

        if (type.IsArray)
        {
            // C# writes the rank of the outer array first, while the full name of the type writes it last
            var elementType = type;
            while (elementType.IsArray)
            {
                elementType = elementType.GetElementType()!;
            }

            Append(builder, elementType);
            for (var arrayType = type; arrayType.IsArray; arrayType = arrayType.GetElementType()!)
            {
                builder.Append('[').Append(',', arrayType.GetArrayRank() - 1).Append(']');
            }

            return;
        }

        builder.Append("global::");
        if (!string.IsNullOrEmpty(type.Namespace))
        {
            foreach (var part in type.Namespace.Split('.'))
            {
                AppendIdentifier(builder, part);
                builder.Append('.');
            }
        }

        // The innermost type holds the generic arguments of all the types that contain it
        var declaringTypes = new Stack<Type>();
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            declaringTypes.Push(current);
        }

        var genericArguments = type.GetGenericArguments();
        var genericArgumentIndex = 0;
        while (declaringTypes.TryPop(out var current))
        {
            var name = current.Name.AsSpan();
            var arityIndex = name.IndexOf('`');
            AppendIdentifier(builder, arityIndex < 0 ? name : name[..arityIndex]);

            var genericArgumentCount = current.GetGenericArguments().Length;
            if (genericArgumentIndex < genericArgumentCount)
            {
                builder.Append('<');
                Append(builder, genericArguments[genericArgumentIndex++]);
                while (genericArgumentIndex < genericArgumentCount)
                {
                    builder.Append(", ");
                    Append(builder, genericArguments[genericArgumentIndex++]);
                }

                builder.Append('>');
            }

            if (declaringTypes.Count > 0)
            {
                builder.Append('.');
            }
        }
    }

    private static void AppendIdentifier(StringBuilder builder, ReadOnlySpan<char> identifier)
    {
        if (SyntaxFacts.GetKeywordKind(identifier.ToString()) is not SyntaxKind.None)
        {
            builder.Append('@');
        }

        builder.Append(identifier);
    }
}
