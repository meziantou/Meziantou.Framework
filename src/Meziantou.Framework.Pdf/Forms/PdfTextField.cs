using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>A text field (ISO 32000-2, 12.7.5.3): a box the user types a text in.</summary>
public sealed class PdfTextField : PdfFormField
{
    private static readonly PdfName MaxLenName = PdfName.Create("MaxLen");

    internal PdfTextField(PdfInteractiveForm form, PdfDictionary dictionary, PdfReference? reference, PdfFormField? parent)
        : base(form, dictionary, reference, parent)
    {
    }

    /// <summary>
    /// Gets or sets the text of the field (<c>/V</c>). Setting it writes the appearances of the widgets (12.7.4.3) with
    /// the font, size and color of the default appearance (<c>/DA</c>), so that the text is shown and printed, and
    /// flattened, by every viewer. A text longer than <see cref="MaxLength"/> is cut to this length.
    /// </summary>
    /// <remarks>The text replaces the rich text of the field (<c>/RV</c>), which would show the previous value.</remarks>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public override string? Value
    {
        get => base.Value;
        set
        {
            if (IsReadOnly)
                throw new InvalidOperationException($"The field '{FullName}' is read-only");

            SetText(value);
            PdfFieldAppearance.Update(this);
        }
    }

    /// <summary>
    /// Sets the value of the field and the text its widgets show for it, as a format script does (ISO 32000-2, 12.6.3):
    /// the value (<c>/V</c>) keeps <paramref name="value"/>, such as <c>1234.5</c>, and the appearance shows
    /// <paramref name="displayText"/>, such as <c>$1,234.50</c>.
    /// </summary>
    /// <param name="value">The value. It is cut to <see cref="MaxLength"/>.</param>
    /// <param name="displayText">The text shown, or <see langword="null"/> to show the value.</param>
    /// <exception cref="InvalidOperationException">The field is read-only.</exception>
    public void SetValue(string? value, string? displayText)
    {
        if (IsReadOnly)
            throw new InvalidOperationException($"The field '{FullName}' is read-only");

        SetText(value);
        PdfFieldAppearance.Update(this, displayText);
    }

    /// <summary>Gets a value indicating whether the field can have several lines (bit 13 of <see cref="PdfFormField.Flags"/>).</summary>
    public bool IsMultiline => HasFlag(13);

    /// <summary>Gets a value indicating whether the text is a password, shown as asterisks (bit 14 of <see cref="PdfFormField.Flags"/>).</summary>
    public bool IsPassword => HasFlag(14);

    /// <summary>Gets a value indicating whether the field is divided into <see cref="MaxLength"/> cells of one character (bit 25 of <see cref="PdfFormField.Flags"/>).</summary>
    public bool IsComb => HasFlag(25) && MaxLength is not null;

    /// <summary>Gets the maximum length of the text (<c>/MaxLen</c>, inherited), or <see langword="null"/> when it has none.</summary>
    public int? MaxLength => GetInherited(MaxLenName) is PdfInteger { Value: >= 0 and <= int.MaxValue } value ? (int)value.Value : null;

    private void SetText(string? value)
    {
        if (value is not null && MaxLength is { } maxLength && value.Length > maxLength)
        {
            // The two parts of a surrogate pair are one character: half of it is not a text
            var isPairCut = maxLength > 0 && char.IsSurrogatePair(value[maxLength - 1], value[maxLength]);
            value = value[..(isPairCut ? maxLength - 1 : maxLength)];
        }

        SetValueEntry(value is null ? null : PdfString.FromText(value));
    }
}
