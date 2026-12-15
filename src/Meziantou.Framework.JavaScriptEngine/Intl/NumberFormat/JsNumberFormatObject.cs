using Meziantou.Framework.Globalization;
using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.JavaScriptEngine.Intl;

/// <summary>An Intl.NumberFormat instance: an ordinary object with the [[InitializedNumberFormat]] internal slot.</summary>
internal sealed class JsNumberFormatObject(JsObject prototype) : JsObject(prototype, ObjectClass.Intl)
{
    /// <summary>Gets the slots that the formatting reads (shared with the Meziantou.Framework.Globalization.* packages).</summary>
    public NumberFormatRecord Record { get; } = new(static () => CldrData.Default.Supplemental);

    public string Locale { get => Record.Locale; set => Record.Locale = value; }

    public CldrLocale DataLocale { get => Record.DataLocale; set => Record.DataLocale = value; }

    public string NumberingSystem { get => Record.NumberingSystem; set => Record.NumberingSystem = value; }

    public string Style { get => Record.Style; set => Record.Style = value; }

    public string? Currency { get => Record.Currency; set => Record.Currency = value; }

    public string CurrencyDisplay { get => Record.CurrencyDisplay; set => Record.CurrencyDisplay = value; }

    public string CurrencySign { get => Record.CurrencySign; set => Record.CurrencySign = value; }

    public string? Unit { get => Record.Unit; set => Record.Unit = value; }

    public string UnitDisplay { get => Record.UnitDisplay; set => Record.UnitDisplay = value; }

    public string Notation { get => Record.Notation; set => Record.Notation = value; }

    public string CompactDisplay { get => Record.CompactDisplay; set => Record.CompactDisplay = value; }

    public string? UseGrouping { get => Record.UseGrouping; set => Record.UseGrouping = value; }

    public string SignDisplay { get => Record.SignDisplay; set => Record.SignDisplay = value; }

    public NumberPattern? StylePattern { get => Record.StylePattern; set => Record.StylePattern = value; }

    public NumberPattern? DecimalPattern { get => Record.DecimalPattern; set => Record.DecimalPattern = value; }

    public NumberPattern? CurrencyAlphaNextToNumberPattern { get => Record.CurrencyAlphaNextToNumberPattern; set => Record.CurrencyAlphaNextToNumberPattern = value; }

    public string? CurrencyText { get => Record.CurrencyText; set => Record.CurrencyText = value; }

    public int? MinimumGroupingDigits { get => Record.MinimumGroupingDigits; set => Record.MinimumGroupingDigits = value; }

    public DigitOptions Digits => Record.Digits;

    public NumberSymbols Symbols => Record.Symbols;

    public string? NumberingSystemDigits => Record.NumberingSystemDigits;

    public bool IsPercentUnit => Record.IsPercentUnit;

    public PluralRules PluralRules => Record.PluralRules;

    /// <summary>[[BoundFormat]]</summary>
    public JsFunction? BoundFormat { get; set; }
}
