using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Merges the sources of the same assembly built for several target frameworks. What every target framework declares is written once,
/// and the rest is written in conditional blocks, so evaluating the directives for a target framework gives the source of this target framework.
/// </summary>
internal sealed class PublicApiMultiTargetModelMerger
{
    private const string Indentation = "    ";

    private static readonly HashSet<string> TypeModifiers = new(StringComparer.Ordinal)
    {
        "public", "protected", "internal", "private", "new", "static", "abstract", "sealed", "closed", "readonly", "ref", "unsafe", "partial",
    };

    private static readonly HashSet<string> TypeKeywords = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "enum", "union",
    };

    private readonly ImmutableArray<string> _conditions;

    private PublicApiMultiTargetModelMerger(IEnumerable<string> conditions)
    {
        _conditions = [.. conditions.OrderBy(static condition => condition, StringComparer.Ordinal)];
    }

    /// <param name="modelsByCondition">The models by the condition that is only true for their target framework. See <see cref="PublicApiTargetFramework.GetPreprocessorConditions(IReadOnlyList{string}, string)"/>.</param>
    /// <param name="assemblyName">The name of the assembly.</param>
    public static PublicApiModel Merge(IReadOnlyDictionary<string, PublicApiModel> modelsByCondition, string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(modelsByCondition);

        if (modelsByCondition.Count == 0)
            throw new ArgumentException("At least one model must be provided.", nameof(modelsByCondition));

        if (modelsByCondition.Count == 1)
            return modelsByCondition.Values.Single();

        return new PublicApiMultiTargetModelMerger(modelsByCondition.Keys).MergeModels(modelsByCondition, assemblyName);
    }

    /// <summary>Merges the sources of the same type.</summary>
    internal static string MergeTypeSources(IReadOnlyDictionary<string, string> sourcesByCondition)
    {
        return new PublicApiMultiTargetModelMerger(sourcesByCondition.Keys).MergeType(sourcesByCondition);
    }

    private PublicApiModel MergeModels(IReadOnlyDictionary<string, PublicApiModel> modelsByCondition, string assemblyName)
    {
        var typesByQualifiedName = new SortedDictionary<string, Dictionary<string, PublicApiTypeModel>>(StringComparer.Ordinal);
        foreach (var condition in _conditions)
        {
            foreach (var type in modelsByCondition[condition].Types)
            {
                if (!typesByQualifiedName.TryGetValue(type.QualifiedName, out var typeByCondition))
                {
                    typeByCondition = new Dictionary<string, PublicApiTypeModel>(StringComparer.Ordinal);
                    typesByQualifiedName[type.QualifiedName] = typeByCondition;
                }

                typeByCondition[condition] = type;
            }
        }

        var mergedTypes = typesByQualifiedName.Values.Select(typeByCondition => typeByCondition.Values.First() with
        {
            Source = MergeType(typeByCondition.ToDictionary(static item => item.Key, static item => item.Value.Source, StringComparer.Ordinal)),
        });

        // Each assembly attribute is on its own line
        var assemblyAttributes = new StringBuilder();
        AppendMergedMembers(assemblyAttributes, _conditions.ToDictionary(static condition => condition, condition => ParseLines(modelsByCondition[condition].AssemblyAttributesSource), StringComparer.Ordinal), indentationLevel: 0);

        return new PublicApiModel(assemblyName, assemblyAttributes.ToString(), [.. mergedTypes], AssemblyReferences: []);
    }

    private string MergeType(IReadOnlyDictionary<string, string> sourcesByCondition)
    {
        if (sourcesByCondition.Count == _conditions.Length)
        {
            if (AreAllEqual(sourcesByCondition.Values))
                return sourcesByCondition[_conditions[0]];

            if (TryMergeBlocks(sourcesByCondition, out var mergedSource))
                return mergedSource;
        }

        var sb = new StringBuilder();
        AppendConditionalSegment(sb, _conditions.ToDictionary(
            static condition => condition,
            condition => sourcesByCondition.TryGetValue(condition, out var source) ? [new SourceMember(source, source)] : ImmutableArray<SourceMember>.Empty,
            StringComparer.Ordinal), indentationLevel: 0);
        return sb.ToString();
    }

    /// <summary>Merges the declarations of a type or of an extension block found in every target framework.</summary>
    private bool TryMergeBlocks(IReadOnlyDictionary<string, string> sourcesByCondition, out string mergedSource)
    {
        mergedSource = string.Empty;
        var blocks = new Dictionary<string, SourceBlock>(StringComparer.Ordinal);
        foreach (var condition in _conditions)
        {
            if (!TryParseBlock(sourcesByCondition[condition], out var block))
                return false;

            blocks.Add(condition, block);
        }

        if (!TryMergeDeclarations(blocks, out var mergedDeclaration))
            return false;

        var sb = new StringBuilder();
        AppendMergedMembers(sb, SelectMembers(static block => block.LeadingLines), indentationLevel: 0);
        sb.Append(mergedDeclaration);
        sb.AppendLine("{");
        AppendMergedMembers(sb, SelectMembers(static block => block.Members), indentationLevel: 1);
        sb.AppendLine("}");
        AppendMergedMembers(sb, SelectMembers(static block => block.TrailingLines), indentationLevel: 0);
        mergedSource = sb.ToString();
        return true;

        Dictionary<string, ImmutableArray<SourceMember>> SelectMembers(Func<SourceBlock, ImmutableArray<SourceMember>> selector)
        {
            return blocks.ToDictionary(static item => item.Key, item => selector(item.Value), StringComparer.Ordinal);
        }
    }

    // The members found in every target framework are written as is, and the others are written in conditional blocks.
    // The types and the extension blocks are found by their name, and their members are merged the same way.
    private void AppendMergedMembers(StringBuilder sb, Dictionary<string, ImmutableArray<SourceMember>> membersByCondition, int indentationLevel)
    {
        var previousIndexes = _conditions.ToDictionary(static condition => condition, static _ => -1, StringComparer.Ordinal);
        foreach (var member in membersByCondition[_conditions[0]])
        {
            var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var condition in _conditions)
            {
                var index = IndexOf(membersByCondition[condition], member.Key, previousIndexes[condition] + 1);
                if (index < 0)
                    break;

                indexes.Add(condition, index);
            }

            if (indexes.Count != _conditions.Length)
                continue;

            AppendConditionalSegment(sb, _conditions.ToDictionary(
                static condition => condition,
                condition => membersByCondition[condition][(previousIndexes[condition] + 1)..indexes[condition]],
                StringComparer.Ordinal), indentationLevel);

            var commonMembers = _conditions.ToDictionary(static condition => condition, condition => membersByCondition[condition][indexes[condition]], StringComparer.Ordinal);
            if (AreAllEqual(commonMembers.Values.Select(static member => member.Text)))
            {
                AppendIndentedBlock(sb, member.Text, indentationLevel);
            }
            else if (TryMergeBlocks(commonMembers.ToDictionary(static item => item.Key, static item => item.Value.Text, StringComparer.Ordinal), out var mergedSource))
            {
                AppendIndentedBlock(sb, mergedSource, indentationLevel);
            }
            else
            {
                AppendConditionalSegment(sb, commonMembers.ToDictionary(static item => item.Key, static item => ImmutableArray.Create(item.Value), StringComparer.Ordinal), indentationLevel);
            }

            previousIndexes = indexes;
        }

        AppendConditionalSegment(sb, _conditions.ToDictionary(
            static condition => condition,
            condition => membersByCondition[condition][(previousIndexes[condition] + 1)..],
            StringComparer.Ordinal), indentationLevel);
    }

    private static int IndexOf(ImmutableArray<SourceMember> members, string key, int startIndex)
    {
        for (var index = startIndex; index < members.Length; index++)
        {
            if (string.Equals(members[index].Key, key, StringComparison.Ordinal))
                return index;
        }

        return -1;
    }

    private void AppendConditionalSegment(StringBuilder sb, Dictionary<string, ImmutableArray<SourceMember>> segmentByCondition, int indentationLevel)
    {
        var groups = GroupByValue(segmentByCondition.ToDictionary(static item => item.Key, static item => item.Value.Select(static member => member.Text).ToImmutableArray(), StringComparer.Ordinal));
        if (groups.Count == 0)
            return;

        if (groups.Count == 1 && groups[0].Conditions.Length == _conditions.Length)
        {
            AppendMembers(groups[0].Values);
            return;
        }

        for (var index = 0; index < groups.Count; index++)
        {
            AppendIndentedBlock(sb, (index == 0 ? "#if " : "#elif ") + groups[index].Condition, indentationLevel);
            AppendMembers(groups[index].Values);
        }

        AppendIndentedBlock(sb, "#endif", indentationLevel);

        void AppendMembers(ImmutableArray<string> members)
        {
            foreach (var member in members)
            {
                AppendIndentedBlock(sb, member, indentationLevel);
            }
        }
    }

    /// <summary>Groups the target frameworks that have the same values. The ones without any value are not returned.</summary>
    private List<ConditionalGroup> GroupByValue(Dictionary<string, ImmutableArray<string>> valuesByCondition)
    {
        return [.. _conditions
            .Where(condition => !valuesByCondition[condition].IsEmpty)
            .GroupBy(condition => string.Join('\u001f', valuesByCondition[condition]), StringComparer.Ordinal)
            .Select(group => new ConditionalGroup(BuildCondition([.. group]), [.. group], valuesByCondition[group.First()]))
            .OrderBy(static group => group.Condition, StringComparer.Ordinal)];
    }

    private string BuildCondition(ImmutableArray<string> conditions)
    {
        var terms = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var condition in conditions)
        {
            // The platform does not matter when all the target frameworks of the same version are in the condition
            var version = GetVersionSymbol(condition);
            var isWholeVersion = _conditions.All(other => !string.Equals(GetVersionSymbol(other), version, StringComparison.Ordinal) || conditions.Contains(other, StringComparer.Ordinal));
            terms.Add(isWholeVersion ? version : condition);
        }

        return terms.Count == 1 ? terms.Min! : string.Join(" || ", terms.Select(static term => term.Contains(' ', StringComparison.Ordinal) ? "(" + term + ")" : term));
    }

    private static string GetVersionSymbol(string condition)
    {
        var separatorIndex = condition.IndexOf(' ', StringComparison.Ordinal);
        return separatorIndex < 0 ? condition : condition[..separatorIndex];
    }

    /// <summary>
    /// Merges the type declaration lines of every target framework. When they only differ by their base type list, the
    /// shared leading base types stay on the declaration line and only the target-specific ones are wrapped in a
    /// conditional block, which keeps the type itself unconditional.
    /// </summary>
    private bool TryMergeDeclarations(Dictionary<string, SourceBlock> blocks, out string mergedDeclaration)
    {
        mergedDeclaration = string.Empty;
        if (AreAllEqual(blocks.Values.Select(static block => block.Declaration)))
        {
            mergedDeclaration = blocks[_conditions[0]].Declaration + Environment.NewLine;
            return true;
        }

        var declarations = new Dictionary<string, ParsedDeclaration>(StringComparer.Ordinal);
        foreach (var condition in _conditions)
        {
            if (!TryParseDeclaration(blocks[condition].Declaration, out var declaration))
                return false;

            declarations.Add(condition, declaration);
        }

        if (!AreAllEqual(declarations.Values.Select(static declaration => declaration.Head)) || !AreAllEqual(declarations.Values.Select(static declaration => declaration.Trailer)))
            return false;

        var firstDeclaration = declarations[_conditions[0]];
        var commonBaseTypeCount = 0;
        while (declarations.Values.All(declaration => commonBaseTypeCount < declaration.BaseTypes.Length && string.Equals(declaration.BaseTypes[commonBaseTypeCount], firstDeclaration.BaseTypes[commonBaseTypeCount], StringComparison.Ordinal)))
        {
            commonBaseTypeCount++;
        }

        var groups = GroupByValue(declarations.ToDictionary(static item => item.Key, item => item.Value.BaseTypes[commonBaseTypeCount..], StringComparer.Ordinal));
        if (groups.Count == 0)
            return false;

        var sb = new StringBuilder();
        sb.Append(firstDeclaration.Head);
        if (commonBaseTypeCount > 0)
        {
            sb.Append(" : ").AppendJoin(", ", firstDeclaration.BaseTypes.Take(commonBaseTypeCount));
        }

        sb.AppendLine();
        for (var index = 0; index < groups.Count; index++)
        {
            sb.Append(index == 0 ? "#if " : "#elif ").AppendLine(groups[index].Condition);
            sb.Append(Indentation).Append(commonBaseTypeCount > 0 ? ", " : ": ").AppendJoin(", ", groups[index].Values).AppendLine();
        }

        sb.AppendLine("#endif");

        // Generic constraints must follow the base type list, so they cannot stay on the declaration line
        if (firstDeclaration.Trailer.Length > 0)
        {
            sb.Append(Indentation).AppendLine(firstDeclaration.Trailer.Trim());
        }

        mergedDeclaration = sb.ToString();
        return true;
    }

    private static bool TryParseDeclaration(string declaration, out ParsedDeclaration parsedDeclaration)
    {
        parsedDeclaration = null!;

        var constraintsIndex = IndexOfTopLevelToken(declaration, " where ");
        var baseTypesEndIndex = constraintsIndex < 0 ? declaration.Length : constraintsIndex;
        var trailer = declaration[baseTypesEndIndex..];
        var separatorIndex = IndexOfTopLevelToken(declaration[..baseTypesEndIndex], " : ");
        if (separatorIndex < 0)
        {
            parsedDeclaration = new ParsedDeclaration(declaration[..baseTypesEndIndex], [], trailer);
            return true;
        }

        if (!TrySplitTopLevel(declaration[(separatorIndex + 3)..baseTypesEndIndex], out var baseTypes))
            return false;

        parsedDeclaration = new ParsedDeclaration(declaration[..separatorIndex], baseTypes, trailer);
        return true;
    }

    /// <summary>Returns the index of <paramref name="token"/> when it appears outside of any bracket, or -1.</summary>
    private static int IndexOfTopLevelToken(string value, string token)
    {
        var depth = 0;
        for (var index = 0; index < value.Length; index++)
        {
            if (depth == 0 && value.AsSpan(index).StartsWith(token, StringComparison.Ordinal))
                return index;

            switch (value[index])
            {
                case '<' or '(' or '[':
                    depth++;
                    break;

                case '>' or ')' or ']':
                    depth--;
                    if (depth < 0)
                        return -1;

                    break;
            }
        }

        return -1;
    }

    private static bool TrySplitTopLevel(string value, out ImmutableArray<string> parts)
    {
        parts = [];

        var builder = ImmutableArray.CreateBuilder<string>();
        var depth = 0;
        var startIndex = 0;
        for (var index = 0; index <= value.Length; index++)
        {
            switch (index == value.Length ? ',' : value[index])
            {
                case '<' or '(' or '[':
                    depth++;
                    break;

                case '>' or ')' or ']':
                    depth--;
                    if (depth < 0)
                        return false;

                    break;

                case ',' when depth == 0:
                    var part = value[startIndex..index].Trim();
                    if (part.Length == 0)
                        return false;

                    builder.Add(part);
                    startIndex = index + 1;
                    break;
            }
        }

        if (depth != 0)
            return false;

        parts = builder.ToImmutable();
        return true;
    }

    /// <summary>Parses a type or an extension block: the lines of the attributes and directives, the declaration line, the members between braces, and the directives that follow.</summary>
    private static bool TryParseBlock(string source, out SourceBlock block)
    {
        block = null!;

        var declarationIndex = GetDeclarationIndex(source);
        var declarationEnd = source.AsSpan(declarationIndex).IndexOfAny('\r', '\n');
        if (declarationEnd < 0)
            return false;

        var declaration = source.Substring(declarationIndex, declarationEnd);
        var key = GetBlockKey(declaration);
        if (key is null)
            return false;

        var openingBraceIndex = SkipWhiteSpaces(source, declarationIndex + declarationEnd);
        if (openingBraceIndex >= source.Length || source[openingBraceIndex] != '{')
            return false;

        var end = FindEndOfMember(source, openingBraceIndex, isEnum: false);
        if (source[end - 1] != '}')
            return false;

        if (!TryParseMembers(source[(openingBraceIndex + 1)..(end - 1)], isEnum: key.StartsWith("enum ", StringComparison.Ordinal), out var members))
            return false;

        block = new SourceBlock(ParseLines(source[..declarationIndex]), declaration, members, ParseLines(source[end..]));
        return true;
    }

    private static ImmutableArray<SourceMember> ParseLines(string source)
    {
        return [.. source.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => new SourceMember(line, line))];
    }

    private static bool TryParseMembers(string body, bool isEnum, out ImmutableArray<SourceMember> members)
    {
        members = [];
        var builder = ImmutableArray.CreateBuilder<SourceMember>();
        var index = SkipWhiteSpaces(body, 0);
        while (index < body.Length)
        {
            var end = FindEndOfMember(body, index, isEnum);
            if (end < 0)
                return false;

            // The directive that ends the context of a member is a part of this member
            var nextIndex = SkipWhiteSpaces(body, end);
            if (body.AsSpan(nextIndex).StartsWith("#nullable restore", StringComparison.Ordinal))
            {
                end = nextIndex + "#nullable restore".Length;
                nextIndex = SkipWhiteSpaces(body, end);
            }

            var text = RemoveSingleIndentationLevel(body[index..end].TrimEnd());
            builder.Add(new SourceMember(isEnum ? text : GetMemberKey(text), text));
            index = nextIndex;
        }

        members = builder.ToImmutable();
        return true;
    }

    private static string GetMemberKey(string member)
    {
        var declaration = member.AsSpan(GetDeclarationIndex(member));
        var declarationEnd = declaration.IndexOfAny('\r', '\n');
        return declarationEnd < 0 ? member : GetBlockKey(declaration[..declarationEnd].ToString()) ?? member;
    }

    /// <summary>Gets what identifies a type or an extension block among the members of a type, or <see langword="null"/> when the line declares another kind of member.</summary>
    private static string? GetBlockKey(string declaration)
    {
        if (declaration.StartsWith("extension(", StringComparison.Ordinal) || declaration.StartsWith("extension<", StringComparison.Ordinal))
            return declaration;

        var index = 0;
        while (true)
        {
            var length = declaration.AsSpan(index).IndexOf(' ');
            if (length < 0)
                return null;

            var word = declaration.Substring(index, length);
            index += length + 1;
            if (TypeModifiers.Contains(word))
                continue;

            if (!TypeKeywords.Contains(word))
                return null;

            var nameLength = declaration.AsSpan(index).IndexOfAny(" <(");
            var name = nameLength < 0 ? declaration[index..] : declaration.Substring(index, nameLength);
            var arity = 0;
            if (nameLength >= 0 && declaration[index + nameLength] == '<')
            {
                var depth = 0;
                for (var i = index + nameLength; i < declaration.Length; i++)
                {
                    if (declaration[i] is '<' or '(' or '[')
                    {
                        depth++;
                    }
                    else if (declaration[i] is '>' or ')' or ']' && --depth == 0)
                    {
                        break;
                    }

                    if (depth == 1 && declaration[i] is '<' or ',')
                    {
                        arity++;
                    }
                }
            }

            return string.Create(CultureInfo.InvariantCulture, $"{word} {name}`{arity}");
        }
    }

    /// <summary>Gets the index of the first line that is not an attribute nor a directive.</summary>
    private static int GetDeclarationIndex(string source)
    {
        var index = 0;
        while (index < source.Length && source[index] is '[' or '#')
        {
            var lineLength = source.AsSpan(index).IndexOfAny('\r', '\n');
            if (lineLength < 0)
                break;

            index = SkipWhiteSpaces(source, index + lineLength);
        }

        return index;
    }

    private static int SkipWhiteSpaces(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    /// <summary>Gets the index that follows a member: its semicolon, its closing brace or its comma (enum). Returns -1 when a closing brace is not opened.</summary>
    private static int FindEndOfMember(string text, int startIndex, bool isEnum)
    {
        var braceDepth = 0;
        var bracketDepth = 0;
        for (var index = startIndex; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '"' or '\'':
                    index = FindEndOfLiteral(text, index);
                    break;

                case '/' when text.AsSpan(index).StartsWith("/*", StringComparison.Ordinal):
                    var commentLength = text.AsSpan(index + 2).IndexOf("*/", StringComparison.Ordinal);
                    index = commentLength < 0 ? text.Length : index + commentLength + 3;
                    break;

                // The generated code only contains directives at the start of the lines
                case '#':
                    var lineLength = text.AsSpan(index).IndexOfAny('\r', '\n');
                    index = lineLength < 0 ? text.Length : index + lineLength;
                    break;

                case '(' or '[':
                    bracketDepth++;
                    break;

                case ')' or ']':
                    bracketDepth--;
                    break;

                // The braces and the commas in parentheses or in brackets are in an argument, such as a new T[] { } expression in an attribute
                case '{' when bracketDepth <= 0:
                    braceDepth++;
                    break;

                case '}' when bracketDepth <= 0:
                    braceDepth--;
                    if (braceDepth < 0)
                        return -1;

                    if (braceDepth == 0)
                        return index + 1;

                    break;

                case ';' when braceDepth == 0 && bracketDepth <= 0:
                case ',' when isEnum && braceDepth == 0 && bracketDepth <= 0:
                    return index + 1;
            }
        }

        return text.Length;
    }

    /// <summary>Gets the index of the closing quote.</summary>
    private static int FindEndOfLiteral(string text, int startIndex)
    {
        for (var index = startIndex + 1; index < text.Length; index++)
        {
            if (text[index] == '\\')
            {
                index++;
            }
            else if (text[index] == text[startIndex])
            {
                return index;
            }
        }

        return text.Length;
    }

    private static string RemoveSingleIndentationLevel(string value)
    {
        return value.ReplaceLineEndings("\n").Replace("\n" + Indentation, "\n", StringComparison.Ordinal).ReplaceLineEndings();
    }

    private static void AppendIndentedBlock(StringBuilder sb, string block, int indentationLevel)
    {
        using var reader = new StringReader(block);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                sb.Append(' ', indentationLevel * Indentation.Length);
            }

            sb.AppendLine(line);
        }
    }

    private static bool AreAllEqual(IEnumerable<string> values)
    {
        return values.Distinct(StringComparer.Ordinal).Take(2).Count() == 1;
    }

    /// <param name="Key">What identifies the member in the other target frameworks: the text of the member, except for the types and the extension blocks, whose members are merged.</param>
    /// <param name="Text">The source of the member, without indentation.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SourceMember(string Key, string Text);

    private sealed record SourceBlock(ImmutableArray<SourceMember> LeadingLines, string Declaration, ImmutableArray<SourceMember> Members, ImmutableArray<SourceMember> TrailingLines);

    private sealed record ParsedDeclaration(string Head, ImmutableArray<string> BaseTypes, string Trailer);

    private sealed record ConditionalGroup(string Condition, ImmutableArray<string> Conditions, ImmutableArray<string> Values);
}
