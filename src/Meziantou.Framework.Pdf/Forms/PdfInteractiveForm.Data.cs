using System.Globalization;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfInteractiveForm
{
    /// <summary>
    /// Exports the values of the terminal fields, which <see cref="PdfFormData.ToFdf"/> and
    /// <see cref="PdfFormData.ToXfdf"/> write. The push buttons and the signature fields have no value to export.
    /// </summary>
    /// <returns>The values, in the order of the fields.</returns>
    /// <remarks>The fields that have the same full name are one field (ISO 32000-2, 12.7.4.2): the name is exported once, with the first value that is set.</remarks>
    public PdfFormData ExportData()
    {
        var data = new PdfFormData();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var field in GetFields())
        {
            PdfFormDataField item;
            switch (field)
            {
                case PdfPushButtonField or PdfSignatureField:
                    continue;
                case PdfChoiceField choice:
                    item = new PdfFormDataField(field.FullName, choice.SelectedValues);
                    break;
                case PdfCheckBoxField or PdfRadioButtonField:
                    item = new PdfFormDataField(field.FullName, field.Value ?? "Off") { IsName = true };
                    break;
                default:
                    item = new PdfFormDataField(field.FullName, field.Value);
                    break;
            }

            if (positions.TryAdd(item.Name, data.Fields.Count))
            {
                data.Fields.Add(item);
            }
            else if (positions[item.Name] is var position && !HasValue(data.Fields[position]) && HasValue(item))
            {
                data.Fields[position] = item;
            }
        }

        return data;

        static bool HasValue(PdfFormDataField item) => item.Value is not null && !(item.IsName && item.Value == "Off");
    }

    /// <summary>
    /// Sets the values of the fields from form data, read from FDF (<see cref="PdfFormData.ParseFdf"/>) or XFDF
    /// (<see cref="PdfFormData.ParseXfdf(string)"/>): each value is set as <see cref="PdfFormField.Value"/> and
    /// <see cref="PdfChoiceField.SetSelectedValues"/> set it, so the appearances of the widgets are written again.
    /// </summary>
    /// <param name="data">The data.</param>
    /// <returns>The fields updated, the names the form does not have, and the values rejected.</returns>
    /// <remarks>
    /// The last value of a name given several times is set. The fields that have the same full name are one field
    /// (ISO 32000-2, 12.7.4.2): they all get the value. A text longer than <see cref="PdfTextField.MaxLength"/> is rejected
    /// rather than cut.
    /// </remarks>
    public PdfFormImportResult ImportData(PdfFormData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var updated = new List<string>();
        var unknown = new List<string>();
        var rejected = new Dictionary<string, string>(StringComparer.Ordinal);
        // Only the last value of a name is set: a data file can name a field, or many fields of the same name, many times
        var last = new Dictionary<string, PdfFormDataField>(StringComparer.Ordinal);
        foreach (var item in data.Fields)
        {
            last[item.Name] = item;
        }

        foreach (var item in data.Fields)
        {
            if (!ReferenceEquals(last[item.Name], item))
                continue;

            var fields = GetFieldIndex().Find(item.Name).ToList();
            if (fields.Count == 0)
            {
                unknown.Add(item.Name);
                continue;
            }

            fields.RemoveAll(field => !field.IsTerminal);
            if (fields.Count == 0)
            {
                rejected[item.Name] = "The field is not a terminal field: its value is the value of its children";
                continue;
            }

            // The buttons of the same name share their value, which one of them at least has as a state
            var state = item.Value is null or "Off" ? null : fields.Where(field => field is PdfCheckBoxField or PdfRadioButtonField).Select(field => PdfFieldAppearance.FindOnState(field, item.Value)).FirstOrDefault(name => name is not null);
            string? error = null;
            foreach (var field in fields)
            {
                try
                {
                    SetValue(field, item, state);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or PdfException)
                {
                    error ??= ex.Message;
                }
            }

            if (error is null)
            {
                updated.Add(item.Name);
            }
            else
            {
                rejected[item.Name] = error;
            }
        }

        return new PdfFormImportResult(updated, unknown, rejected);

        static void SetValue(PdfFormField field, PdfFormDataField item, PdfName? state)
        {
            switch (field)
            {
                case PdfPushButtonField or PdfSignatureField:
                    throw new NotSupportedException("The field has no value");
                case PdfChoiceField choice:
                    choice.SetSelectedValues(item.Values);
                    break;
                case PdfCheckBoxField or PdfRadioButtonField when state is not null && !field.IsReadOnly && PdfFieldAppearance.FindOnState(field, state.Value) is null:
                    PdfFieldAppearance.SetState(field, state);
                    break;
                case PdfCheckBoxField or PdfRadioButtonField:
                    field.Value = item.Value is "Off" ? null : item.Value;
                    break;
                case PdfTextField { MaxLength: { } maxLength } when item.Value?.Length > maxLength:
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The value is longer than the maximum length of the field ({maxLength})"));
                default:
                    field.Value = item.Value;
                    break;
            }
        }
    }
}
