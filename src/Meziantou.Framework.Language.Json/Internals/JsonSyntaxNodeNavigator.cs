using Meziantou.Framework.Json;

namespace Meziantou.Framework.Language.Json.Internals;

internal sealed class JsonSyntaxNodeNavigator : JsonPathNavigator<JsonSyntaxNode>
{
    public override bool IsPure => true;

    public static JsonSyntaxNodeNavigator Instance { get; } = new();

    private JsonSyntaxNodeNavigator()
    {
    }

    public override JsonPathNodeKind GetKind(JsonSyntaxNode? value)
    {
        return value switch
        {
            JsonDocumentSyntax document => GetKind(document.Value),
            JsonObjectSyntax => JsonPathNodeKind.Object,
            JsonArraySyntax => JsonPathNodeKind.Array,
            JsonStringSyntax => JsonPathNodeKind.String,
            JsonNumberSyntax => JsonPathNodeKind.Number,
            JsonLiteralSyntax literal => literal.Kind() is SyntaxKind.JsonTrueLiteral or SyntaxKind.JsonFalseLiteral ? JsonPathNodeKind.Boolean : JsonPathNodeKind.Null,
            _ => JsonPathNodeKind.Null,
        };
    }

    public override bool TryGetPropertyValue(JsonSyntaxNode? value, string name, out JsonSyntaxNode? result)
    {
        if (value is JsonDocumentSyntax document)
            return TryGetPropertyValue(document.Value, name, out result);

        // The last of several members with the same name, as the other navigators do
        if (value is JsonObjectSyntax obj && obj.GetMember(name) is { } member)
        {
            result = member.Value;
            return true;
        }

        result = null;
        return false;
    }

    /// <summary>The members of an object are searched one by one, so looking up each of them would take quadratic time.</summary>
    public override bool HasConstantTimePropertyLookup => false;

    public override IEnumerable<JsonPathProperty<JsonSyntaxNode>> GetProperties(JsonSyntaxNode? value)
    {
        if (value is JsonDocumentSyntax document)
        {
            value = document.Value;
        }

        if (value is not JsonObjectSyntax obj)
            yield break;

        foreach (var member in obj.Members)
        {
            yield return new JsonPathProperty<JsonSyntaxNode>(member.Name, member.Value);
        }
    }

    public override int GetArrayLength(JsonSyntaxNode? value)
    {
        if (value is JsonDocumentSyntax document)
            return GetArrayLength(document.Value);

        return value is JsonArraySyntax array ? array.ElementCount : 0;
    }

    public override bool TryGetElement(JsonSyntaxNode? value, int index, out JsonSyntaxNode? result)
    {
        if (value is JsonDocumentSyntax document)
            return TryGetElement(document.Value, index, out result);

        if (value is JsonArraySyntax array && index >= 0 && index < array.ElementCount)
        {
            result = array.GetElement(index);
            return true;
        }

        result = null;
        return false;
    }

    public override bool TryGetString(JsonSyntaxNode? value, out string? result)
    {
        if (value is JsonStringSyntax syntax)
        {
            result = syntax.Value;
            return true;
        }

        result = null;
        return false;
    }

    public override bool TryGetNumber(JsonSyntaxNode? value, out double result)
    {
        if (value is JsonNumberSyntax syntax && double.TryParse(syntax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            return true;

        result = 0;
        return false;
    }

    // Numbers that round to the same double, such as 1e-400 and 0, are told apart by their text
    public override bool TryGetNumberText(JsonSyntaxNode? value, [NotNullWhen(true)] out string? result)
    {
        if (value is JsonNumberSyntax syntax)
        {
            result = syntax.Text;
            return true;
        }

        result = null;
        return false;
    }

    public override bool TryGetBoolean(JsonSyntaxNode? value, out bool result)
    {
        if (value is JsonLiteralSyntax literal)
        {
            switch (literal.Kind())
            {
                case SyntaxKind.JsonTrueLiteral:
                    result = true;
                    return true;
                case SyntaxKind.JsonFalseLiteral:
                    result = false;
                    return true;
            }
        }

        result = false;
        return false;
    }
}
