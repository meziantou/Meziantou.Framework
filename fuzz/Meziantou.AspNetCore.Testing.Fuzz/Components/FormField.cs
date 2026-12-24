namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

/// <summary>A form element of a <see cref="FormModel"/>.</summary>
internal sealed class FormField(int id, FormFieldKind kind)
{
    public int Id { get; } = id;

    public FormFieldKind Kind { get; } = kind;

    public string? Value { get; set; }

    public bool Checked { get; set; }

    /// <summary>Gets the values of the options of a <c>select</c>. The value of the element is one of them, or null when there is none.</summary>
    public List<string> Options { get; } = [];

    /// <summary>Gets or sets a value indicating whether the element handles the <c>input</c> event.</summary>
    public bool HasHandler { get; set; }

    /// <summary>Gets or sets a value indicating whether the handler removes the element.</summary>
    public bool IsRemovedByHandler { get; set; }
}
