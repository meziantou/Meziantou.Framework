using Meziantou.Framework.Language.Ini.Internals;
using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

/// <summary>Finds the mistakes that depend on several entries of a document, which no entry can carry.</summary>
/// <remarks>
/// They are the section names and keys a document uses more than once, and the lines indented as if they continued a key
/// without a value. An edit of one entry can make another one right or wrong, so they are worked out from the root of a
/// tree rather than attached to its nodes.
/// </remarks>
internal static class DocumentValidator
{
    /// <summary>Returns the diagnostics of <paramref name="document"/>, in source order, at their offset in it.</summary>
    public static List<SyntaxDiagnosticInfo> Validate(IniDocumentSyntax document)
    {
        var result = new List<SyntaxDiagnosticInfo>();
        var options = document.Options;
        var duplicates = options.ReportDuplicates ? new DuplicateTracker(options.SectionNameComparer, options.NameComparer) : null;
        var reportIndentation = options.EffectiveAllowMultilineValues;
        if (duplicates is null && !reportIndentation)
            return result;

        // The key without a value the next line would continue, were it indented more.
        GreenToken? keyWithoutValue = null;
        var entries = document.GetSlot(0);
        var count = GreenNodeList.Count(entries);
        var position = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = GreenNodeList.ElementAt(entries, i);
            if (entry is null)
                continue;

            if (keyWithoutValue is not null
                && IniDocumentSyntax.FirstToken(entry) is { } first
                && IniDocumentSyntax.GetIndentation(first.LeadingTrivia).Length > IniDocumentSyntax.GetIndentation(keyWithoutValue.LeadingTrivia).Length)
            {
                result.Add(new SyntaxDiagnosticInfo(position + first.GetLeadingTriviaWidth(), Math.Max(first.Width, 1), IniDiagnosticDescriptors.UnexpectedContinuation, keyWithoutValue.Text));
            }

            keyWithoutValue = null;
            switch ((SyntaxKind)entry.RawKind)
            {
                case SyntaxKind.IniSection:
                    duplicates?.EnterSection(entry.GetSlot(1) as GreenToken, position + entry.GetSlotOffset(1), result);
                    break;

                case SyntaxKind.IniProperty when entry.GetSlot(0) is GreenToken { IsMissing: false } key:
                    duplicates?.AddKey(key, position, result);
                    if (reportIndentation && entry.GetSlot(1) is null or { IsMissing: true } && IniDocumentSyntax.EndsItsLine(entry, options))
                    {
                        keyWithoutValue = key;
                    }

                    break;
            }

            position += entry.FullWidth;
        }

        return result;
    }

    /// <summary>Finds the section names and keys a document uses more than once.</summary>
    /// <remarks>Sections that share a name are one section, so a key is a duplicate if any of them already has it.</remarks>
    private sealed class DuplicateTracker(StringComparer sectionComparer, StringComparer keyComparer)
    {
        private readonly Dictionary<string, HashSet<string>> _keysBySection = new(sectionComparer);
        private HashSet<string> _currentKeys = new(keyComparer);
        private string _currentSectionDescription = "the global section";

        /// <param name="nameToken">The name of the section, which may be missing.</param>
        /// <param name="offset">The offset of <paramref name="nameToken"/>, with its trivia, in the document.</param>
        /// <param name="diagnostics">The list to add the diagnostics to.</param>
        public void EnterSection(GreenToken? nameToken, int offset, List<SyntaxDiagnosticInfo> diagnostics)
        {
            if (nameToken is null or { IsMissing: true })
            {
                // Keys under a header without a name belong to no section that can be named again.
                _currentSectionDescription = "a section without a name";
                _currentKeys = new HashSet<string>(keyComparer);
                return;
            }

            var name = nameToken.ValueText;
            _currentSectionDescription = $"the section '{name}'";
            if (_keysBySection.TryGetValue(name, out var keys))
            {
                diagnostics.Add(new SyntaxDiagnosticInfo(offset + nameToken.GetLeadingTriviaWidth(), nameToken.Width, IniDiagnosticDescriptors.DuplicateSection, name));
            }
            else
            {
                keys = new HashSet<string>(keyComparer);
                _keysBySection.Add(name, keys);
            }

            _currentKeys = keys;
        }

        /// <param name="keyToken">The key.</param>
        /// <param name="offset">The offset of <paramref name="keyToken"/>, with its trivia, in the document.</param>
        /// <param name="diagnostics">The list to add the diagnostics to.</param>
        public void AddKey(GreenToken keyToken, int offset, List<SyntaxDiagnosticInfo> diagnostics)
        {
            if (!_currentKeys.Add(keyToken.Text))
            {
                diagnostics.Add(new SyntaxDiagnosticInfo(offset + keyToken.GetLeadingTriviaWidth(), keyToken.Width, IniDiagnosticDescriptors.DuplicateKey, keyToken.Text, _currentSectionDescription));
            }
        }
    }
}
