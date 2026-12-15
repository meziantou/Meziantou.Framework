namespace Meziantou.Framework.Globalization;

/// <summary>How the names of the languages show their region and script.</summary>
public enum LanguageDisplay
{
    /// <summary>The name of the dialect when the CLDR has one: "British English", "Simplified Chinese".</summary>
    Dialect,

    /// <summary>The name of the language with its script and region: "English (United Kingdom)", "Chinese (Simplified)".</summary>
    Standard,
}
