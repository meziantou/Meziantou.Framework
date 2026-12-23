using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

// https://referencesource.microsoft.com/#System.Web/UI/DataBinder.cs,bc4362a9cfc4c370,references
public static class DataBinder
{
    private static readonly char[] IndexExprStartChars = ['[', '('];

    // A weak table does not keep the types alive, so collectible AssemblyLoadContexts can be unloaded
    private static readonly ConditionalWeakTable<Type, PropertyDescriptorCollection> PropertyCache = new();

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static object? Eval(object? container, string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        expression = expression.Trim();
        if (expression.Length is 0)
        {
            throw new ArgumentException("expression is empty or whitespaces", nameof(expression));
        }

        if (container is null)
        {
            return null;
        }

        var expressionParts = SplitExpression(expression);
        return Eval(container, expressionParts);
    }

    // Splits the expression at the dots, except the ones inside an index, such as Items["a.b"] or Values[1.5]
    private static string[] SplitExpression(string expression)
    {
        var parts = new List<string>();
        var partStart = 0;
        var position = 0;
        while (position < expression.Length)
        {
            var c = expression[position];
            if (c is '[' or '(')
            {
                var indexEnd = FindIndexEnd(expression, position + 1);
                if (indexEnd < 0)
                    break;

                position = indexEnd + 1;
                continue;
            }

            if (c == '.')
            {
                parts.Add(expression[partStart..position]);
                partStart = position + 1;
            }

            position++;
        }

        parts.Add(expression[partStart..]);
        return [.. parts];
    }

    // Returns the position of the character that closes the index starting at indexStart, or -1.
    // An index that starts with a quote ends after the matching quote, so it can contain any character.
    private static int FindIndexEnd(string expression, int indexStart)
    {
        var position = indexStart;
        while (position < expression.Length && char.IsWhiteSpace(expression[position]))
        {
            position++;
        }

        if (position < expression.Length && expression[position] is '"' or '\'')
        {
            var closingQuote = expression.IndexOf(expression[position], position + 1, StringComparison.Ordinal);
            if (closingQuote < 0)
                return -1;

            position = closingQuote + 1;
        }

        var end = expression.AsSpan(position).IndexOfAny(']', ')');
        return end < 0 ? -1 : position + end;
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    private static object? Eval(object? container, string[] expressionParts)
    {
        object? prop;
        int i;

        for (prop = container, i = 0; (i < expressionParts.Length) && (prop is not null); i++)
        {
            var expr = expressionParts[i];
            var indexedExpr = expr.IndexOfAny(IndexExprStartChars) >= 0;

            if (!indexedExpr)
            {
                prop = GetPropertyValue(prop, expr);
            }
            else
            {
                prop = GetIndexedPropertyValue(prop, expr);
            }
        }

        return prop;
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static string Eval(object container, string expression, string format)
    {
        var value = Eval(container, expression);

        if ((value is null) || (value == DBNull.Value))
        {
            return "";
        }
        else
        {
            if (string.IsNullOrEmpty(format))
            {
                return value.ToString() ?? "";
            }
            else
            {
                return string.Format(provider: null, format, value);
            }
        }
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    private static PropertyDescriptorCollection GetPropertiesFromCache(object container)
    {
        // We don't cache if the object implements ICustomTypeDescriptor.
        if (container is not ICustomTypeDescriptor)
        {
            return PropertyCache.GetValue(container.GetType(), TypeDescriptor.GetProperties);
        }

        return TypeDescriptor.GetProperties(container);
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static object? GetPropertyValue(object container, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(container);

        if (string.IsNullOrEmpty(propertyName))
            throw new ArgumentNullException(nameof(propertyName));

#if !NET11_0_OR_GREATER
        if (CanSkipTypeDescriptor(container) && FindProperty(container.GetType(), propertyName) is { } property)
            return property.GetValue(container);
#endif

        var pd = GetPropertiesFromCache(container).Find(propertyName, ignoreCase: true);
        if (pd is not null)
        {
            return pd.GetValue(container);
        }
        else
        {
            throw new ArgumentException($"Databinding: '{container.GetType().FullName}' does not contain a property with the name '{propertyName}'", nameof(propertyName));
        }
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static string GetPropertyValue(object container, string propertyName, string format)
    {
        var value = GetPropertyValue(container, propertyName);
        if (value is null || value == DBNull.Value)
        {
            return "";
        }
        else
        {
            if (string.IsNullOrEmpty(format))
            {
                return value.ToString() ?? "";
            }
            else
            {
                return string.Format(provider: null, format, value);
            }
        }
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static object? GetIndexedPropertyValue(object container, string expression)
    {
        ArgumentNullException.ThrowIfNull(container);

        if (string.IsNullOrEmpty(expression))
            throw new ArgumentNullException(nameof(expression));

        var indexExprStart = expression.IndexOfAny(IndexExprStartChars);
        if (indexExprStart < 0)
            throw CreateInvalidIndexedExpressionException(expression);

        // Read all the indexes before evaluating the expression, so an invalid expression is always reported
        var indexes = new List<object>();
        var position = indexExprStart;
        while (position < expression.Length)
        {
            var c = expression[position];
            if (char.IsWhiteSpace(c))
            {
                position++;
                continue;
            }

            var indexEnd = c is '[' or '(' ? FindIndexEnd(expression, position + 1) : -1;
            if (indexEnd < 0)
                throw CreateInvalidIndexedExpressionException(expression);

            var index = ParseIndex(expression.AsSpan(position + 1, indexEnd - position - 1).Trim());
            if (index is null)
                throw CreateInvalidIndexedExpressionException(expression);

            indexes.Add(index);
            position = indexEnd + 1;
        }

        var value = indexExprStart is 0 ? container : GetPropertyValue(container, expression[..indexExprStart]);
        foreach (var index in indexes)
        {
            if (value is null)
                return null;

            value = GetIndexedValue(value, index, expression);
        }

        return value;
    }

    private static ArgumentException CreateInvalidIndexedExpressionException(string expression)
    {
        return new ArgumentException($"Databinding: '{expression}' is not a valid indexed expression.", nameof(expression));
    }

    // Returns a string for a quoted index and for an index that is not an integer, or null when the index is empty
    private static object? ParseIndex(ReadOnlySpan<char> index)
    {
        if (index.IsEmpty)
            return null;

        if (index.Length >= 2 && index[0] is '"' or '\'' && index[^1] == index[0])
            return index[1..^1].ToString();

        if (char.IsDigit(index[0]) && int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIndex))
            return parsedIndex;

        return index.ToString();
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    private static object? GetIndexedValue(object collection, object index, string expression)
    {
        if (index is int intIndex)
        {
            if (collection is Array array)
                return array.GetValue(intIndex);

            if (collection is IList list)
                return list[intIndex];
        }

        var propInfo = collection.GetType().GetProperty("Item", BindingFlags.Public | BindingFlags.Instance, binder: null, returnType: null, [index.GetType()], modifiers: null);
        if (propInfo is not null)
            return propInfo.GetValue(collection, [index]);

        throw new ArgumentException($"Databinding: '{collection.GetType().FullName}' does not allow the indexed access of '{expression}'.", nameof(expression));
    }

    [RequiresUnreferencedCode("TypeDescriptor use reflection")]
    public static string? GetIndexedPropertyValue(object container, string propertyName, string format)
    {
        var value = GetIndexedPropertyValue(container, propertyName);
        if (value is null || Convert.IsDBNull(value))
        {
            return "";
        }
        else
        {
            if (string.IsNullOrEmpty(format))
            {
                return value.ToString();
            }
            else
            {
                return string.Format(provider: null, format, value);
            }
        }
    }

#if !NET11_0_OR_GREATER
    // Before .NET 11, TypeDescriptor keeps the types it describes alive, so a collectible AssemblyLoadContext could not be unloaded
    private static bool CanSkipTypeDescriptor(object container)
    {
        var type = container.GetType();
        return type.IsCollectible && container is not ICustomTypeDescriptor && !type.IsDefined(typeof(TypeDescriptionProviderAttribute), inherit: true);
    }

    [RequiresUnreferencedCode("Use reflection")]
    private static PropertyInfo? FindProperty(Type type, string propertyName)
    {
        // A property can hide the property of a base class
        for (var currentType = type; currentType is not null; currentType = currentType.BaseType)
        {
            foreach (var property in currentType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) && property.CanRead && property.GetIndexParameters().Length is 0)
                    return property;
            }
        }

        return null;
    }
#endif
}
