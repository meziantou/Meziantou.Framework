using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Contacts;

/// <summary>A value of a vCard with its types: an email address, a telephone number, a URL...</summary>
public sealed class VCardValue
{
    /// <summary>Creates a value.</summary>
    /// <param name="value">The value.</param>
    /// <param name="types">The types, such as <c>work</c>, <c>home</c>, <c>cell</c>, <c>voice</c> or <c>pref</c>.</param>
    public VCardValue(string value, params IEnumerable<string> types)
    {
        ArgumentNullException.ThrowIfNull(value);
        Value = value;
        Types = [.. types.Select(type => type.ToLowerInvariant())];
    }

    /// <summary>Gets or sets the value.</summary>
    public string Value { get; set; }

    /// <summary>Gets the types, in lower case, such as <c>work</c>, <c>home</c>, <c>cell</c>, <c>fax</c> or <c>pref</c>.</summary>
    public IList<string> Types { get; }

    /// <summary>Gets or sets the group of the property (<c>item1</c> in <c>item1.TEL</c>), or <see langword="null"/>. The properties of a group go together: <c>item1.X-ABLABEL</c> in <see cref="VCard.OtherProperties"/> is the label of <c>item1.TEL</c>.</summary>
    /// <exception cref="ArgumentException">The value has a line break.</exception>
    public string? Group
    {
        get;
        set
        {
            ContentLineName.ThrowIfLineBreak(value);
            field = value;
        }
    }

    /// <summary>Gets the parameters of the property other than its types, such as <c>VALUE=uri</c> or <c>PREF=2</c>. <c>PREF</c> is the order of preference, from 1 to 100, of a value with the type <c>pref</c>; it is 1 when there is no parameter.</summary>
    public IList<ContentLineParameter> Parameters { get; } = [];

    /// <summary>Gets whether the value has a type.</summary>
    /// <param name="type">The type, without case.</param>
    /// <returns><see langword="true"/> when the value has the type.</returns>
    public bool HasType(string type) => Types.Contains(type, StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the number of a <c>tel:</c> URI ([RFC 3966]) as a text, with its extension, or <see langword="null"/> for the other values. The other parameters of the URI are lost.</summary>
    internal string? GetTelephoneNumber()
    {
        const string Scheme = "tel:";
        var type = Parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, "VALUE", StringComparison.OrdinalIgnoreCase))?.Values.FirstOrDefault();
        if (!string.Equals(type, "uri", StringComparison.OrdinalIgnoreCase) || !Value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = Value[Scheme.Length..].Split(';');
        if (parts[0].Length == 0)
        {
            return null;
        }

        var number = Uri.UnescapeDataString(parts[0]);
        const string ExtensionPrefix = "ext=";
        var extension = parts.Skip(1).FirstOrDefault(part => part.StartsWith(ExtensionPrefix, StringComparison.OrdinalIgnoreCase))?[ExtensionPrefix.Length..];
        return string.IsNullOrEmpty(extension) ? number : number + " ext. " + Uri.UnescapeDataString(extension);
    }

    /// <summary>Returns the value.</summary>
    /// <returns>The value.</returns>
    public override string ToString() => Value;
}
