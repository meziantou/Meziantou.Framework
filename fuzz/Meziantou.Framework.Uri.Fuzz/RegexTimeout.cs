using System.Runtime.CompilerServices;

namespace UriFuzz;

internal static class RegexTimeout
{
    // The differential targets match the same patterns with WebPlatform, whose regular expressions have no timeout: as
    // documented, an application that matches untrusted patterns sets a default timeout (catastrophic backtracking)
    [ModuleInitializer]
    internal static void SetDefaultRegexTimeout() => AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(1));
}
