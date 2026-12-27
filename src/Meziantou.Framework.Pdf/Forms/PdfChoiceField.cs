using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>A choice field (ISO 32000-2, 12.7.5.4): a list box or a combo box.</summary>
public sealed class PdfChoiceField : PdfFormField
{
    private static readonly PdfName OptName = PdfName.Create("Opt");
    private static readonly PdfName IName = PdfName.Create("I");

    internal PdfChoiceField(PdfInteractiveForm form, PdfDictionary dictionary, PdfReference? reference, PdfFormField? parent)
        : base(form, dictionary, reference, parent)
    {
    }

    /// <summary>Gets a value indicating whether the field is a combo box, a drop-down list (bit 18 of <see cref="PdfFormField.Flags"/>); otherwise it is a list box.</summary>
    public bool IsComboBox => HasFlag(18);

    /// <summary>Gets a value indicating whether a combo box also accepts a text that is not an option (bit 19 of <see cref="PdfFormField.Flags"/>).</summary>
    public bool IsEditable => HasFlag(19);

    /// <summary>Gets a value indicating whether several options can be chosen (bit 22 of <see cref="PdfFormField.Flags"/>).</summary>
    public bool IsMultiSelect => HasFlag(22);

    /// <summary>Gets the options (<c>/Opt</c>, inherited).</summary>
    public IReadOnlyList<PdfChoiceOption> Options => GetInherited(OptName) is PdfArray options ? Form.GetOptions(options) : [];

    /// <summary>Reads an array of options.</summary>
    /// <param name="options">The array (<c>/Opt</c>), which is tracked.</param>
    /// <param name="changeScope">The scope of the changes of the document.</param>
    /// <param name="isCacheable">Whether the options change only when the tracked objects do: the data of a stream is not tracked.</param>
    internal static IReadOnlyList<PdfChoiceOption> ReadOptions(PdfArray options, byte changeScope, out bool isCacheable)
    {
        isCacheable = true;
        var result = new List<PdfChoiceOption>();
        for (var i = 0; i < options.Count; i++)
        {
            var item = options.GetResolved(i);
            if (item is PdfArray { Count: >= 2 } pair)
            {
                pair.Track(changeScope);
                var (first, second) = (pair.GetResolved(0), pair.GetResolved(1));
                isCacheable &= first is not PdfStream && second is not PdfStream;
                if (ToText(first) is { } value)
                {
                    result.Add(new PdfChoiceOption(value, ToText(second) ?? value));
                }
            }
            else if (ToText(item) is { } text)
            {
                isCacheable &= item is not PdfStream;
                result.Add(new PdfChoiceOption(text, text));
            }
            else
            {
                isCacheable &= item is not (PdfArray or PdfStream);
            }
        }

        return result.AsReadOnly();
    }

    /// <summary>Gets the chosen values: the value (<c>/V</c>), a text or an array of texts.</summary>
    public IReadOnlyList<string> SelectedValues => GetInherited(VName) switch
    {
        PdfArray array => [.. array.Select(item => ToText(PdfReference.ResolveIfReference(item))).OfType<string>()],
        var value when ToText(value) is { } text => [text],
        _ => [],
    };

    /// <summary>Gets or sets the chosen value, or the first of them; setting it writes the appearances of the widgets.</summary>
    /// <exception cref="ArgumentException">The value is not an option, and the field is not an editable combo box.</exception>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public override string? Value
    {
        get => SelectedValues.Count > 0 ? SelectedValues[0] : null;
        set => SetSelectedValues(value is null ? [] : [value]);
    }

    /// <summary>Chooses values: the value (<c>/V</c>), the indexes of the options (<c>/I</c>) and the appearances of the widgets are written.</summary>
    /// <param name="values">The values: the export values of options, or a text for an editable combo box.</param>
    /// <exception cref="ArgumentException">A value is not an option and the field is not an editable combo box, or several values are given to a field that is not multi-select.</exception>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public void SetSelectedValues(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (IsReadOnly)
            throw new InvalidOperationException($"The field '{FullName}' is read-only");

        var list = values.ToList();
        if (list.Count > 1 && !IsMultiSelect)
            throw new ArgumentException($"The field '{FullName}' accepts one value", nameof(values));

        // The first option of each value
        var options = Options;
        var optionIndexes = new Dictionary<string, int>(options.Count, StringComparer.Ordinal);
        for (var i = 0; i < options.Count; i++)
        {
            optionIndexes.TryAdd(options[i].Value, i);
        }

        // The indexes are in ascending order, whatever the order of the values (12.7.5.4, table 234)
        var selected = new SortedSet<int>();
        foreach (var value in list)
        {
            if (optionIndexes.TryGetValue(value, out var index))
            {
                selected.Add(index);
            }
            else if (!(IsComboBox && IsEditable))
            {
                throw new ArgumentException($"'{value}' is not an option of the field '{FullName}'", nameof(values));
            }
        }

        SetValueEntry(list.Count switch
        {
            0 => null,
            1 => PdfString.FromText(list[0]),
            _ => new PdfArray(list.Select(PdfString.FromText)),
        });
        Dictionary[IName] = selected.Count > 0 ? new PdfArray(selected.Select(index => PdfInteger.Get(index))) : null;
        PdfFieldAppearance.Update(this);
    }
}
