using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.Globalization.Cldr;

internal static partial class CldrSource
{
    public static partial CldrLocaleData Locales => CldrData.Default.Locales;

    public static partial CldrSupplemental Supplemental => CldrData.Default.Supplemental;
}
