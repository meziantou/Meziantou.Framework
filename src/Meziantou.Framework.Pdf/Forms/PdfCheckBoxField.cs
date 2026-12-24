using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>A check box (ISO 32000-2, 12.7.5.2.3): a button that is on or off.</summary>
public sealed class PdfCheckBoxField : PdfFormField
{
    internal PdfCheckBoxField(PdfInteractiveForm form, PdfDictionary dictionary, PdfReference? reference, PdfFormField? parent)
        : base(form, dictionary, reference, parent)
    {
    }

    /// <summary>
    /// Gets the name of the on state: the appearance state of the widgets that is not <c>Off</c>, such as <c>Yes</c>. The
    /// widgets of a check box can have different on states, such as <c>Yes</c> and <c>No</c>: it is then the first one.
    /// </summary>
    public string OnValue => GetOnState().Value;

    /// <summary>
    /// Gets or sets the value: the on state when the box is checked, <c>Off</c> otherwise. Setting <see langword="null"/> or
    /// <c>Off</c> unchecks it. When the widgets have different on states, setting one of them checks the widgets that have it
    /// and unchecks the others.
    /// </summary>
    /// <exception cref="ArgumentException">The value is neither an on state nor <c>Off</c>.</exception>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public override string? Value
    {
        get => base.Value;
        set
        {
            var state = value switch
            {
                null or "Off" => OffName,
                _ when PdfFieldAppearance.FindOnState(this, value) is { } found => found,
                _ when GetOnState() is var onState && onState.Value == value => onState,
                _ => throw new ArgumentException($"'{value}' is not an on state of the check box '{FullName}'", nameof(value)),
            };
            SetState(state);
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the box is checked: its value (<c>/V</c>) and the appearance state of its
    /// widgets (<c>/AS</c>) are the on state, or <c>Off</c>. Setting it to <see langword="true"/> uses <see cref="OnValue"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public bool IsChecked
    {
        get => Value is { } value && value != "Off";
        set => SetState(value ? GetOnState() : OffName);
    }

    private PdfName GetOnState() => PdfFieldAppearance.GetOnStates(this).FirstOrDefault() ?? PdfName.Create("Yes");

    private void SetState(PdfName state)
    {
        if (IsReadOnly)
            throw new InvalidOperationException($"The field '{FullName}' is read-only");

        PdfFieldAppearance.SetState(this, state);
    }
}
