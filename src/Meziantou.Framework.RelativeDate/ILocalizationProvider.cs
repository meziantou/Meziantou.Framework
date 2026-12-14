namespace Meziantou.Framework;

/// <summary>Provides an interface for retrieving localized strings for relative date formatting.</summary>
/// <remarks>
/// Implement this interface to provide custom localization for <see cref="RelativeDate"/>.
/// The default implementation uses embedded resource files for Czech, Dutch, English, French, German, Italian, Japanese, Korean, Polish, Portuguese, Russian, Simplified Chinese, Spanish, Traditional Chinese and Turkish translations.
/// <para>
/// In some languages, such as Arabic, Polish and Russian, the form of a unit depends on the count. For these languages, <see cref="RelativeDate"/> first asks for
/// the name of the text followed by the plural category of the count in the Unicode CLDR (<c>_Zero</c>, <c>_One</c>, <c>_Two</c>, <c>_Few</c> or <c>_Many</c>), such as <c>ManyDaysAgo_Few</c>.
/// When the provider returns an empty string, <see cref="RelativeDate"/> asks for the name without the suffix.
/// </para>
/// </remarks>
public interface ILocalizationProvider
{
    /// <summary>Gets a localized string for the specified resource name and culture.</summary>
    /// <param name="name">The name of the resource string (e.g., "Now", "OneSecondAgo", "InManyDays").</param>
    /// <param name="culture">The culture for which to retrieve the localized string. If <see langword="null"/>, the current culture is used.</param>
    /// <returns>The localized string, or an empty string if the resource is not found.</returns>
    string GetString(string name, CultureInfo? culture);
}
