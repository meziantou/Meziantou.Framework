namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

/// <summary>The state that a <see cref="FormComponent"/> renders, and the events its handlers got.</summary>
internal sealed class FormModel
{
    public List<FormField> Fields { get; } = [];

    /// <summary>Gets or sets a value indicating whether the form handles the <c>input</c> events that bubble.</summary>
    public bool HasHandler { get; set; }

    public List<string> Events { get; } = [];
}
