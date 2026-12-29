using System.Text;

namespace Meziantou.Framework.Mermaid.Internals.ClassDiagrams;

/// <summary>Writes a <see cref="ClassDiagram"/> as Mermaid.</summary>
internal static class ClassDiagramWriter
{
    public static void Write(StringBuilder builder, ClassDiagram diagram)
    {
        var configuration = new List<string>();
        if (diagram.HideEmptyMembersBox)
        {
            configuration.Add("hideEmptyMembersBox: true");
        }

        if (diagram.Padding != 8)
        {
            configuration.Add("diagramPadding: " + MermaidStyle.Number(diagram.Padding));
        }

        // A nested namespace is written with its short name, as Mermaid qualifies it by its parent. The other identifiers are
        // written as they are: this option keeps the parser from nesting or qualifying them.
        var qualified = diagram.Namespaces.All(ns => IsQualified(ns, parent: null));
        if (!qualified)
        {
            configuration.Add("hierarchicalNamespaces: false");
        }

        MermaidWriterHelpers.WriteFrontMatter(builder, diagram, "class", configuration);
        builder.Append("classDiagram\n");
        if (diagram.Direction is not DiagramDirection.TopToBottom)
        {
            builder.Append("    direction ").Append(MermaidCommon.FormatDirection(diagram.Direction)).Append('\n');
        }

        MermaidWriterHelpers.WriteAccessibility(builder, diagram, 1);
        var written = new HashSet<ClassDiagramElement>(ReferenceEqualityComparer.Instance);
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ns in diagram.Namespaces)
        {
            WriteNamespace(builder, ns, parent: null, qualified, 1, written, namespaces);
        }

        foreach (var item in diagram.Classes)
        {
            WriteClass(builder, item, 1, written);
        }

        foreach (var relation in diagram.Relations)
        {
            foreach (var end in new[] { relation.From, relation.To })
            {
                if (end is ClassDiagramClass item && !written.Contains(item))
                {
                    WriteClass(builder, item, 1, written);
                }
            }
        }

        foreach (var relation in diagram.Relations)
        {
            WriteRelation(builder, relation);

            // Only the lollipop end of a relation declares an interface
            WriteInterface(relation.From, relation.FromEnd);
            WriteInterface(relation.To, relation.ToEnd);
        }

        if (diagram.Interfaces.FirstOrDefault(item => !written.Contains(item)) is { } missing)
            throw new ArgumentException($"The interface '{missing.Id}' cannot be written as Mermaid: no relation has it as its lollipop end.", nameof(diagram));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in written)
        {
            if (!ids.Add(element.Id))
                throw new ArgumentException($"The identifier '{element.Id}' is used by several classes or interfaces.", nameof(diagram));
        }

        void WriteInterface(ClassDiagramElement element, ClassRelationEnd end)
        {
            if (element is not ClassDiagramInterface)
                return;

            if (end is not ClassRelationEnd.Lollipop)
                throw new ArgumentException($"The interface '{element.Id}' cannot be written as Mermaid: it is an end of a relation that is not a lollipop.", nameof(diagram));

            if (element.Label is { } label && !string.Equals(label.Text, element.Id, StringComparison.Ordinal))
                throw new ArgumentException($"The label of the interface '{element.Id}' cannot be written as Mermaid.", nameof(diagram));

            written.Add(element);
        }

        foreach (var note in diagram.Notes)
        {
            builder.Append("    note ");
            if (note.Class is { } target)
            {
                if (!written.Contains(target))
                {
                    WriteClass(builder.Remove(builder.Length - 9, 9), target, 1, written);
                    builder.Append("    note ");
                }

                builder.Append("for ").Append(FormatName(target.Id)).Append(' ');
            }

            builder.Append(MermaidText.EncodeQuoted(new DiagramText(note.Text.Text))).Append('\n');
        }

        foreach (var (name, style) in diagram.ClassDefinitions)
        {
            ValidateClassName(name);
            builder.Append("    classDef ").Append(name).Append(' ').Append(MermaidStyle.Format(style)).Append('\n');
        }

        foreach (var element in written)
        {
            foreach (var className in element.CssClasses)
            {
                if (className.Length is 0 || !className.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
                    throw new ArgumentException($"The class name '{className}' of '{element.Id}' cannot be written as Mermaid: use letters, digits, '_' and '-'.", nameof(diagram));

                builder.Append("    cssClass \"").Append(element.Id).Append("\" ").Append(className).Append('\n');
            }

            if (!MermaidStyle.IsEmpty(element.Style))
            {
                builder.Append("    style ").Append(FormatName(element.Id)).Append(' ').Append(MermaidStyle.Format(element.Style!)).Append('\n');
            }

            if (element.Link is not null || element.Tooltip is not null)
            {
                builder.Append("    click ").Append(FormatName(element.Id)).Append(element.Link is null ? " call callback()" : " href " + Quote(element.Link));
                if (element.Tooltip is not null)
                {
                    builder.Append(' ').Append(Quote(element.Tooltip));
                }

                builder.Append('\n');
            }
        }
    }

    /// <summary>Indicates whether the identifiers of a namespace and of the ones it contains are those that Mermaid gives to nested blocks.</summary>
    private static bool IsQualified(ClassDiagramNamespace ns, ClassDiagramNamespace? parent, int depth = 0)
    {
        if (depth > 64)
            return false;

        var name = parent is null ? ns.Id : ns.Id.StartsWith(parent.Id + ".", StringComparison.Ordinal) ? ns.Id[(parent.Id.Length + 1)..] : string.Empty;
        return name.Length > 0 && !name.Contains('.', StringComparison.Ordinal) && ns.Namespaces.All(child => IsQualified(child, ns, depth + 1));
    }

    private static void WriteNamespace(StringBuilder builder, ClassDiagramNamespace ns, ClassDiagramNamespace? parent, bool qualified, int indent, HashSet<ClassDiagramElement> written, HashSet<string> namespaces)
    {
        if (!namespaces.Add(ns.Id) || indent > 64)
            throw new ArgumentException($"The namespace '{ns.Id}' is in the diagram twice.", nameof(ns));

        // The parser gives the name as it is written as the label of a nested namespace, and no label to the others
        var name = qualified && parent is not null ? ns.Id[(parent.Id.Length + 1)..] : ns.Id;
        var label = ns.Label?.Text ?? ns.Id;
        builder.AppendIndent(indent).Append("namespace ").Append(FormatName(name));
        if (!string.Equals(label, name, StringComparison.Ordinal))
        {
            builder.Append("[\"").Append(MermaidText.EncodePlain(label)).Append("\"]");
        }

        builder.Append(" {\n");
        foreach (var child in ns.Namespaces)
        {
            WriteNamespace(builder, child, ns, qualified, indent + 1, written, namespaces);
        }

        foreach (var item in ns.Classes)
        {
            WriteClass(builder, item, indent + 1, written);
        }

        builder.AppendIndent(indent).Append("}\n");
    }

    private static void WriteClass(StringBuilder builder, ClassDiagramClass item, int indent, HashSet<ClassDiagramElement> written)
    {
        if (!written.Add(item))
            return;

        builder.AppendIndent(indent).Append("class ").Append(FormatName(item.Id));
        if (item.GenericType is { Length: > 0 } generic)
        {
            // A %% between tildes does not start a comment, but the directives are removed wherever they are
            var text = "~" + generic + "~";
            if (generic.AsSpan().IndexOfAny('\n', '\r') >= 0 || generic.Contains("%%{", StringComparison.Ordinal) || ClassDiagramParser.FindGenericEnd(text, 0) != text.Length - 1)
                throw new ArgumentException($"The generic type '{generic}' of '{item.Id}' cannot be written as Mermaid: it contains a line break or a directive, or its '~' are not balanced.", nameof(item));

            builder.Append(text);
        }

        if (item.Label is not null)
        {
            builder.Append("[\"").Append(MermaidText.EncodePlain(item.Label.Text)).Append("\"]");
        }

        if (item.Annotations.Count is 0 && item.Members.Count is 0)
        {
            builder.Append('\n');
            return;
        }

        builder.Append(" {\n");
        foreach (var annotation in item.Annotations)
        {
            if (annotation.Length is 0)
                throw new ArgumentException($"The annotation '{annotation}' cannot be written as Mermaid.", nameof(item));

            builder.AppendIndent(indent + 1).Append("<<").Append(EncodeAnnotation(annotation)).Append(">>\n");
        }

        foreach (var member in item.Members)
        {
            if (member.Text.Length is 0)
                throw new ArgumentException($"An empty member of '{item.Id}' cannot be written as Mermaid.", nameof(item));

            builder.AppendIndent(indent + 1).Append(FormatMember(member)).Append('\n');
        }

        builder.AppendIndent(indent).Append("}\n");
    }

    /// <summary>
    /// Writes a member, its visibility first and its classifiers last. The text is read with the entity codes decoded, so
    /// every character that would read differently is an HTML entity (<c>&amp;#123;</c>, which does not start like a
    /// visibility): the braces, the classifiers and the visibility
    /// characters where they would be read as such, the line breaks and the comments. A member of white space only, which
    /// is an empty line of the box, is written with entities too.
    /// </summary>
    private static string FormatMember(ClassMember member)
    {
        var text = member.Text.Trim();
        var isWhiteSpace = text.Length is 0;
        if (isWhiteSpace)
        {
            text = member.Text;
        }

        var builder = new StringBuilder();
        builder.Append(member.Visibility switch
        {
            ClassMemberVisibility.Public => "+",
            ClassMemberVisibility.Private => "-",
            ClassMemberVisibility.Protected => "#",
            ClassMemberVisibility.Package => "~",
            _ => string.Empty,
        });

        var close = text.AsSpan().LastIndexOf(')');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var encode = isWhiteSpace || c switch
            {
                '#' or '&' or '}' or '{' or '\n' or '\r' or '\u2028' or '\u2029' or '\u0085' or ';' => true,
                '%' => i + 1 < text.Length && text[i + 1] == '%',
                '$' or '*' => i == text.Length - 1 || i == close + 1,
                '<' => i == 0 && text.Length > 1 && text[1] == '<',
                '+' or '-' or '~' => i == 0,
                _ => false,
            };

            if (encode)
            {
                builder.Append("&#").Append(((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
            else
            {
                builder.Append(c);
            }
        }

        if (member.IsAbstract)
        {
            builder.Append('*');
        }

        if (member.IsStatic)
        {
            builder.Append('$');
        }

        return builder.ToString();
    }

    /// <summary>Encodes the characters of an annotation that would end it or the block of the class.</summary>
    private static string EncodeAnnotation(string annotation)
    {
        var builder = new StringBuilder(annotation.Length);
        for (var i = 0; i < annotation.Length; i++)
        {
            var c = annotation[i];
            var encode = c is '#' or '&' or '}' or '{' or '\n' or '\r' or '\u2028' or '\u2029' or '\u0085' || (c == '>' && i + 1 < annotation.Length && annotation[i + 1] == '>') || (c == '>' && i == annotation.Length - 1) || (c == '%' && i + 1 < annotation.Length && annotation[i + 1] == '%');

            // The reading trims the annotation before it decodes the entity codes: they keep the white space at its ends
            encode = encode || ((i is 0 || i == annotation.Length - 1) && char.IsWhiteSpace(c));
            if (encode)
            {
                builder.Append("&#").Append(((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static void WriteRelation(StringBuilder builder, ClassRelation relation)
    {
        builder.Append("    ").Append(FormatName(relation.From.Id)).Append(' ');
        if (relation.FromCardinality is { } fromCardinality)
        {
            builder.Append(Quote(fromCardinality)).Append(' ');
        }

        builder.Append(relation.FromEnd switch
        {
            ClassRelationEnd.Arrow => "<",
            ClassRelationEnd.Inheritance => "<|",
            ClassRelationEnd.Composition => "*",
            ClassRelationEnd.Aggregation => "o",
            ClassRelationEnd.Lollipop => "()",
            _ => string.Empty,
        });
        builder.Append(relation.IsDashed ? ".." : "--");
        builder.Append(relation.ToEnd switch
        {
            ClassRelationEnd.Arrow => ">",
            ClassRelationEnd.Inheritance => "|>",
            ClassRelationEnd.Composition => "*",
            ClassRelationEnd.Aggregation => "o",
            ClassRelationEnd.Lollipop => "()",
            _ => string.Empty,
        });
        builder.Append(' ');
        if (relation.ToCardinality is { } toCardinality)
        {
            builder.Append(Quote(toCardinality)).Append(' ');
        }

        builder.Append(FormatName(relation.To.Id));
        if (relation.Label is { IsEmpty: false } label)
        {
            var text = MermaidText.EncodePlain(label.Text).Trim();
            if (text.Length > 0)
            {
                builder.Append(" : ").Append(text);
            }
        }

        builder.Append('\n');
    }

    private static string Quote(string value) => MermaidText.QuoteAttribute(value);

    /// <summary>Writes a name as is when it reads back as itself, and between backticks otherwise.</summary>
    private static string FormatName(string id)
    {
        if (IsSimpleName(id))
            return id;

        if (id.AsSpan().IndexOfAny("`\n\r\",") >= 0)
            throw new ArgumentException($"The name '{id}' cannot be written as Mermaid.", nameof(id));

        return "`" + id + "`";
    }

    private static bool IsSimpleName(string id)
    {
        if (id.Length is 0 || id is "class" or "namespace" or "note" or "direction" or "style" or "classDef" or "cssClass" or "click" or "link" or "callback" || id.StartsWith("accTitle", StringComparison.Ordinal) || id.StartsWith("accDescr", StringComparison.Ordinal))
            return false;

        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];
            if (char.IsLetterOrDigit(c) || c == '_')
                continue;

            if (char.IsHighSurrogate(c) && i + 1 < id.Length && char.IsLowSurrogate(id[i + 1]))
            {
                i++;
                continue;
            }

            if (c is '-' or '.' && i > 0 && i + 1 < id.Length && id[i + 1] != c && id[i + 1] is not ('-' or '.' or '|' or '>' or '*' or 'o' or '('))
                continue;

            return false;
        }

        return true;
    }

    private static void ValidateClassName(string name)
    {
        if (name.Length is 0 || MermaidCommon.IsComment(name) || name.Any(c => char.IsWhiteSpace(c) || c is ',' or ';'))
            throw new ArgumentException($"The class name '{name}' cannot be written as Mermaid.", nameof(name));
    }
}
