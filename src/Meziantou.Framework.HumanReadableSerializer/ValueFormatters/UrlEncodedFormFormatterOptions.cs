namespace Meziantou.Framework.HumanReadable.ValueFormatters;

/// <summary>Provides options for formatting URL-encoded form data.</summary>
public sealed record UrlEncodedFormFormatterOptions
{
    /// <summary>Gets or sets whether to order properties alphabetically, by name.</summary>
    /// <remarks>The values of a repeated name keep their order, as it has a meaning in a form.</remarks>
    public bool OrderProperties { get; set; } = true;

    /// <summary>Gets or sets whether to unescape URL-encoded names and values.</summary>
    /// <remarks>When <see cref="PrettyFormat"/> is <see langword="false"/>, the separators (<c>%</c>, <c>&amp;</c>, <c>+</c> and <c>=</c>) stay escaped.</remarks>
    public bool UnescapeValues { get; set; } = true;

    /// <summary>Gets or sets whether to format the output in a pretty, human-readable format.</summary>
    public bool PrettyFormat { get; set; } = true;
}
