namespace Meziantou.Framework.Language.Ini.Internals;

/// <summary>Every diagnostic the INI parser can produce.</summary>
internal static class IniDiagnosticDescriptors
{
    public static readonly DiagnosticDescriptor ExpectedSectionName = Error("INI0001", "Expected a section name", "Expected an INI section name.");
    public static readonly DiagnosticDescriptor ExpectedClosingBracket = Error("INI0002", "Expected a closing bracket", "Expected ']'.");
    public static readonly DiagnosticDescriptor ExpectedKey = Error("INI0003", "Expected a key", "Expected an INI key.");
    public static readonly DiagnosticDescriptor ExpectedSeparator = Error("INI0004", "Expected a key/value separator", "Expected {0}.");
    public static readonly DiagnosticDescriptor ExpectedEndOfLine = Error("INI0005", "Expected the end of the line", "Expected the end of the line after {0}, found '{1}'.");
    public static readonly DiagnosticDescriptor DuplicateSection = Warning("INI0006", "Duplicate section", "The section '{0}' is already defined.");
    public static readonly DiagnosticDescriptor DuplicateKey = Warning("INI0007", "Duplicate key", "The key '{0}' is already defined in {1}.");
    public static readonly DiagnosticDescriptor UnexpectedContinuation = Error("INI0008", "Unexpected indentation", "This line is indented as if it continued the value of '{0}', which has none.");
    public static readonly DiagnosticDescriptor InvalidEscapeSequence = Error("INI0009", "Invalid escape sequence", "'\\{0}' is not an escape sequence of git configuration files.");
    public static readonly DiagnosticDescriptor UnclosedQuote = Error("INI0010", "Unclosed quote", "The quote is not closed before the end of the line.");
    public static readonly DiagnosticDescriptor InvalidGitKey = Error("INI0011", "Invalid git key", "'{0}' is not a key of git configuration files: a letter, then letters, digits, and '-'.");
    public static readonly DiagnosticDescriptor InvalidGitSectionName = Error("INI0012", "Invalid git section name", "'{0}' is not a section name of git configuration files: letters, digits, '-', and '.', then an optional subsection in double quotes, without whitespace around them.");

    private static DiagnosticDescriptor Error(string id, string title, string messageFormat) => new(id, title, messageFormat, DiagnosticSeverity.Error);
    private static DiagnosticDescriptor Warning(string id, string title, string messageFormat) => new(id, title, messageFormat, DiagnosticSeverity.Warning);
}
