namespace Meziantou.Framework.Pdf;

/// <summary>The result of <see cref="PdfInteractiveForm.SynchronizeXfaData"/>.</summary>
public sealed class PdfXfaSynchronizationResult
{
    internal PdfXfaSynchronizationResult(IReadOnlyList<string> updatedFields, IReadOnlyDictionary<string, string> skippedFields)
    {
        UpdatedFields = updatedFields;
        SkippedFields = skippedFields;
    }

    /// <summary>Gets the fully qualified names of the fields whose value was written to the data of the XFA form.</summary>
    public IReadOnlyList<string> UpdatedFields { get; }

    /// <summary>
    /// Gets the fields whose value was not written, by their fully qualified names, with the reason: a field the template
    /// does not have, a rich text field, a list box with several choices, a field without data binding or with a global
    /// binding, a binding that is not a path of names or whose path has more than 256 parts, a name of the template that is not an XML name, a field that has
    /// no value (a push button or a signature).
    /// </summary>
    public IReadOnlyDictionary<string, string> SkippedFields { get; }
}
