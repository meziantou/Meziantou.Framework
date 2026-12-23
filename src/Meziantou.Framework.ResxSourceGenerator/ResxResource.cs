using Meziantou.Framework.Collections;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>A resource, with the values of all its cultures.</summary>
internal sealed class ResxResource(ResxEntry entry)
{
    /// <summary>Gets the entry of the neutral file, or of the first localized file when the neutral one does not have the resource.</summary>
    public ResxEntry Entry { get; } = entry;

    /// <summary>Gets or sets the C# type of a resource that is not a text, or <see langword="null"/> when it is not supported.</summary>
    public string? TypeName { get; set; }

    public ImmutableEquatableArray<ResxParameter> Parameters { get; set; } = entry.Parameters;

    /// <summary>Gets or sets the number of arguments that no culture exceeds.</summary>
    public int ArgumentCount { get; set; }

    /// <summary>Gets or sets a value indicating whether the text of <see cref="Entry"/> can be formatted.</summary>
    public bool IsFormat { get; set; } = true;

    public bool HasFormatMethod => IsFormat && ArgumentCount > 0;
}
