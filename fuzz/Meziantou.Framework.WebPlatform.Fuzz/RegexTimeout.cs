using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Fuzz;

internal static class RegexTimeout
{
    // The regular expressions of the URL patterns are user-supplied ECMAScript regular expressions, which have no timeout:
    // as documented, an application that matches untrusted patterns sets a default timeout (catastrophic backtracking)
    [ModuleInitializer]
    internal static void SetDefaultRegexTimeout() => AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(1));
}
