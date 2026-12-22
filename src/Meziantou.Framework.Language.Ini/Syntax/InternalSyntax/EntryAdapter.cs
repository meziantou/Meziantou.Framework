namespace Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

/// <summary>Writes the entries that go into a document the way the document reads them.</summary>
/// <remarks>
/// An entry built without options, or for the options of another document, can read as something else in this one: in the
/// git dialect, a value that ends with a backslash hides the line below it. What does not read back is written again; the
/// rest keeps its text.
/// </remarks>
internal static class EntryAdapter
{
    /// <summary>Returns <paramref name="entry"/> written so that <paramref name="options"/> read it back.</summary>
    /// <exception cref="ArgumentException">The entry cannot be written that way.</exception>
    public static IniEntrySyntax Adapt(IniEntrySyntax entry, IniParseOptions options)
    {
        if (entry.Options is not null && (ReferenceEquals(entry.Options, options) || entry.Options.Equals(options)))
            return entry;

        var adapted = entry.CreateRed() switch
        {
            Ini.IniPropertySyntax property => Adapt(property, options).Green,
            Ini.IniSectionSyntax section => Adapt(section, options).Green,
            _ => entry,
        };

        return ((IniEntrySyntax)adapted).WithOptions(options);
    }

    private static Ini.IniPropertySyntax Adapt(Ini.IniPropertySyntax property, IniParseOptions options)
    {
        if (!property.KeyToken.IsMissing && !Ini.SyntaxFactory.KeyReadsBack(property.KeyToken.Text, options))
            throw new ArgumentException($"The key '{property.Key}' cannot be written in a document read with these options, which read it as something else.", nameof(property));

        if (property.SeparatorToken.IsKind(SyntaxKind.ColonToken) && !options.EffectiveAllowColonSeparator)
        {
            property = property.WithSeparatorToken(Ini.SyntaxFactory.Token(SyntaxKind.EqualsToken).WithTriviaFrom(property.SeparatorToken));
        }

        return ValueReadsBack(property, options) ? property : property.WithValue(property.Value, options);
    }

    private static bool ValueReadsBack(Ini.IniPropertySyntax property, IniParseOptions options)
    {
        if (property.ValueToken.IsMissing)
            return true;

        if (!Ini.SyntaxFactory.ReadsBackAs(property.ValueToken, options, isContinuation: false, property.ValueToken.ValueText, allowDiagnostics: true))
            return false;

        var continuations = property.ContinuationTokens;
        return continuations.Count == 0
            || (options.EffectiveAllowMultilineValues && continuations.All(token => Ini.SyntaxFactory.ReadsBackAs(token, options, isContinuation: true, token.ValueText, allowDiagnostics: true)));
    }

    private static Ini.IniSectionSyntax Adapt(Ini.IniSectionSyntax section, IniParseOptions options)
    {
        var nameToken = section.NameToken;
        if (nameToken.IsMissing)
            return section;

        var read = Ini.SyntaxFactory.ReadSectionName(nameToken.Text, options);
        if (read is { } same && string.Equals(same.ValueText, nameToken.ValueText, StringComparison.Ordinal))
            return section;

        // The text 'remote "origin"', built for no dialect, is the name git gives another name to.
        var token = Ini.SyntaxFactory.TrySectionName(nameToken.ValueText, options) ?? read
            ?? throw new ArgumentException($"The section name '{section.Name}' cannot be written in a document read with these options, which read it as something else.", nameof(section));

        return section.WithNameToken(token.WithTriviaFrom(nameToken));
    }
}
