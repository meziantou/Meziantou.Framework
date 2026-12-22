namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Tells which paths a pattern can match, so that an index only evaluates the patterns that can match a path. The
///     keys of a pattern parsed with <see cref="GlobOptions.IgnoreCase"/> must be compared ignoring the case.
/// </summary>
internal static class GlobRuleClassifier
{
    // A rule whose last segment matches a few names, such as '[Dd]ebug', is indexed by each of them. Beyond this many
    // names, it is indexed by its first character instead.
    private const int MaxExpandedNameCount = 16;

    /// <summary>Returns the name of a segment that every path that the pattern matches holds, such as <c>node_modules</c> for <c>**/node_modules/**</c>.</summary>
    public static string? GetRequiredSegmentName(Glob glob)
    {
        for (var i = glob._segments.Length - 1; i >= 0; i--)
        {
            var name = glob._segments[i] switch
            {
                LiteralSegment literal => literal.Value,
                LastSegment { InnerSegment: LiteralSegment literal } => literal.Value,
                PathSuffixSegment { Segments: [.., var last] } => last,
                _ => null,
            };

            if (!string.IsNullOrEmpty(name))
                return name;
        }

        return null;
    }

    public static (GlobRuleKind Kind, IEnumerable<string>? Keys, bool DirectoryOnly) Classify(Glob rule)
    {
        ReadOnlySpan<Segment> segments = rule._segments;

        // A gitignore entry ending with a '/' ends with a segment that only matches the directory at the end of the path
        var directoryOnly = false;
        if (segments is [.., DirectoryContentSegment directoryContent])
        {
            if (!ReferenceEquals(directoryContent, DirectoryContentSegment.DirectoryOnly))
                return (GlobRuleKind.Other, null, false);

            directoryOnly = true;
            segments = segments[..^1];
        }

        if (segments.IsEmpty)
            return (GlobRuleKind.Other, null, directoryOnly);

        // The last segment matches the last segment of the path as a whole
        var (kind, keys) = ClassifyLastSegment(segments[^1]);
        return (kind, keys, directoryOnly);
    }

    private static (GlobRuleKind Kind, IEnumerable<string>? Keys) ClassifyLastSegment(Segment segment)
    {
        switch (segment)
        {
            case LastSegment last:
                return ClassifyLastSegment(last.InnerSegment);

            case LiteralSegment literal:
                return (GlobRuleKind.Name, [literal.Value]);

            case PathSuffixSegment { Segments: [.., var name] }:
                return (GlobRuleKind.Name, [name]);

            case EndsWithSegment endsWith when TryGetExtension(endsWith.Value, out var extension):
                return (GlobRuleKind.Extension, [extension]);

            case MatchAllEndsWithSegment endsWith when TryGetExtension(endsWith.Suffix, out var extension):
                return (GlobRuleKind.Extension, [extension]);

            case StartsWithSegment { Value.Length: > 0 } startsWith when !char.IsSurrogate(startsWith.Value[0]):
                return (GlobRuleKind.FirstCharacter, [startsWith.Value[..1]]);

            case RaggedSegment ragged when !ragged.HasAlternation:
            {
                var subSegments = ragged._segments.AsSpan();

                // A segment made of literals and brackets only matches a few names, such as '[Dd]ebug'
                var names = Expand(subSegments, endsWithFirst: false);
                if (names is not null)
                    return (GlobRuleKind.Name, names);

                // A segment that ends with a dot followed by literals and brackets, such as '*.[Cc]ache', only
                // matches the names that have one of a few extensions
                var tailStart = subSegments.Length;
                while (tailStart > 0 && IsFixedLength(subSegments[tailStart - 1]))
                {
                    tailStart--;
                }

                var tail = subSegments[tailStart..];
                if (tailStart > 0 && subSegments[tailStart - 1] is EndsWithSegment)
                {
                    tail = subSegments[(tailStart - 1)..];
                }

                var tails = Expand(tail, endsWithFirst: true);
                if (tails is not null && TryGetExtensions(tails, out var extensions))
                    return (GlobRuleKind.Extension, extensions);

                // The segment rejects a name that does not start with one of these characters, such as
                // '[Tt]est[Rr]esult*'
                if (ragged.FirstRequiredCharacters is { Length: > 0 } firstCharacters && !Array.Exists(firstCharacters, char.IsSurrogate))
                    return (GlobRuleKind.FirstCharacter, firstCharacters.Select(c => c.ToString()));

                break;
            }
        }

        return (GlobRuleKind.Other, null);

        static bool IsFixedLength(Segment segment)
        {
            return segment is LiteralSegment or CharacterSetSegment or CharacterRangeSegment { Range.Length: <= MaxExpandedNameCount } or CharacterRangeIgnoreCaseSegment { Range.Length: <= MaxExpandedNameCount };
        }

        // Every text that the subsegments match, or null when they hold a wildcard or match too many texts. With
        // endsWithFirst, the first subsegment may be a '*' followed by a literal: the texts are then the ends of the
        // texts that the subsegments match, which is all an extension needs.
        static List<string>? Expand(ReadOnlySpan<Segment> subSegments, bool endsWithFirst)
        {
            if (subSegments.IsEmpty)
                return null;

            var result = new List<string> { "" };
            foreach (var subSegment in subSegments)
            {
                ReadOnlySpan<char> characters;
                switch (subSegment)
                {
                    case LiteralSegment literal:
                        for (var i = 0; i < result.Count; i++)
                        {
                            result[i] += literal.Value;
                        }

                        continue;

                    case EndsWithSegment endsWith when endsWithFirst && ReferenceEquals(subSegment, subSegments[0]):
                        for (var i = 0; i < result.Count; i++)
                        {
                            result[i] += endsWith.Value;
                        }

                        continue;

                    case CharacterSetSegment set:
                        characters = set.Set;
                        break;

                    case CharacterRangeSegment range when range.Range.Length <= MaxExpandedNameCount:
                        characters = range.Range.EnumerateCharacters();
                        break;

                    case CharacterRangeIgnoreCaseSegment range when range.Range.Length <= MaxExpandedNameCount:
                        characters = range.Range.EnumerateCharacters();
                        break;

                    default:
                        return null;
                }

                var distinct = new HashSet<char>(characters.ToArray());
                if (distinct.Count == 0 || result.Count * distinct.Count > MaxExpandedNameCount)
                    return null;

                var expanded = new List<string>(result.Count * distinct.Count);
                foreach (var prefix in result)
                {
                    foreach (var c in distinct)
                    {
                        expanded.Add(prefix + c);
                    }
                }

                result = expanded;
            }

            return result;
        }

        // The extension of a name that ends with each text, when each of them holds a dot
        static bool TryGetExtensions(List<string> suffixes, [NotNullWhen(true)] out List<string>? extensions)
        {
            extensions = new List<string>(suffixes.Count);
            foreach (var suffix in suffixes)
            {
                if (!TryGetExtension(suffix, out var extension))
                {
                    extensions = null;
                    return false;
                }

                extensions.Add(extension);
            }

            return true;
        }
    }

    // A name that ends with a text holding a dot has the extension that follows the last dot of this text. A text
    // holding a separator can end a path that spans several segments, so it does not tell the extension of the name.
    private static bool TryGetExtension(string suffix, [NotNullWhen(true)] out string? extension)
    {
        var dotIndex = suffix.AsSpan().LastIndexOf('.');
        if (dotIndex >= 0 && suffix.AsSpan().IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) < 0)
        {
            extension = suffix[(dotIndex + 1)..];
            return true;
        }

        extension = null;
        return false;
    }
}
