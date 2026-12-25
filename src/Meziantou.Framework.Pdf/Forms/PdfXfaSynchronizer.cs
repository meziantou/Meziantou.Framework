using System.Globalization;
using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Writes the values of the fields of an interactive form to the data of its XFA form (XML Forms Architecture 3.3,
/// data binding): each terminal field is matched with the field of the template that has its name, and its value is
/// written to the data node the binding of that field gives.
/// </summary>
internal static class PdfXfaSynchronizer
{
    private const int MaxDepth = 64;
    private const int MaxTemplateFields = 100_000;

    private static readonly PdfName RichValueName = PdfName.Create("RV");

    public static PdfXfaSynchronizationResult Synchronize(PdfXfaForm xfa, IReadOnlyList<PdfFormField> fields)
    {
        var updated = new List<string>();
        var updatedNames = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new Dictionary<string, string>(StringComparer.Ordinal);

        var xdp = xfa.LoadXdp();
        var template = xfa.LoadPacket("template", xdp)?.Root;
        var templateFields = template is null ? [] : ReadTemplate(template);
        var data = xfa.LoadData(xdp);
        var dataIndex = new PdfXfaDataIndex();
        foreach (var field in fields)
        {
            var fullName = field.FullName;
            var reason = Synchronize(field, fullName, template is not null, templateFields, data, dataIndex);

            // Several fields can have the same name: a field written is reported as written
            if (reason is null)
            {
                skipped.Remove(fullName);
                if (updatedNames.Add(fullName))
                {
                    updated.Add(fullName);
                }
            }
            else if (!updatedNames.Contains(fullName))
            {
                skipped[fullName] = reason;
            }
        }

        if (updated.Count > 0)
        {
            xfa.SaveData(data, xdp);
        }

        return new PdfXfaSynchronizationResult(updated, skipped);
    }

    /// <summary>Writes the value of a field to the data, and returns the reason it was not written, or <see langword="null"/>.</summary>
    private static string? Synchronize(PdfFormField field, string fullName, bool hasTemplate, Dictionary<string, TemplateField> templateFields, XElement data, PdfXfaDataIndex dataIndex)
    {
        if (field is PdfPushButtonField or PdfSignatureField)
            return "The field has no value";

        if (!hasTemplate)
            return "The XFA form has no template";

        // The names of the fields generated from a template have the index of each part: form1[0].Page1[0].Name[0]
        var (names, indexes) = SplitName(fullName);
        if (!templateFields.TryGetValue(string.Join('.', names), out var templateField))
            return "The XFA template has no field of this name";

        if (templateField.SkipReason is not null)
            return templateField.SkipReason;

        if (templateField.IsRichText || (field is PdfTextField && (field.HasFlag(26) || field.GetInherited(RichValueName) is not null)))
            return "The field holds rich text, which is not written to the data";

        if (field is PdfChoiceField { IsMultiSelect: true, IsComboBox: false })
            return "The field is a list box with several choices, which is not written to the data";

        // The references of the subforms add up: the data would be nested deeper than the library reads
        var scope = templateField.Path!;
        if (scope.Segments.Count > PdfXfaPath.MaxSegments)
            return $"The data path of the XFA field has more than {PdfXfaPath.MaxSegments} parts";

        var path = PdfXfaPath.Create(scope.FromRecord, scope.Segments.Select(segment => segment.NamePart >= 0 && segment.NamePart < indexes.Count ? (segment.Name, indexes[segment.NamePart]) : (segment.Name, segment.Index)));
        var node = PdfXfaForm.Find(data, path, create: true, dataIndex, out var error);
        if (node is null)
            return error;

        if (PdfXfaForm.IsGroup(node))
            return "The data node of the field is a group of nodes, not a value";

        PdfXfaForm.SetNodeValue(node, GetValue(field, templateField));
        return null;
    }

    private static string? GetValue(PdfFormField field, TemplateField templateField)
    {
        if (field is PdfCheckBoxField)
        {
            // The items of a check button are its on, off and neutral values (XFA 3.3, checkButton)
            var value = field.Value;
            var items = templateField.Items;
            if (value is null or "Off")
                return items.Count >= 2 ? items[1] : "";

            return items.Count == 0 || items.Contains(value, StringComparer.Ordinal) ? value : items[0];
        }

        return field.Value;
    }

    private static (List<string> Names, List<int> Indexes) SplitName(string fullName)
    {
        var names = new List<string>();
        var indexes = new List<int>();
        foreach (var part in fullName.Split('.'))
        {
            var bracket = part.LastIndexOf('[', StringComparison.Ordinal);
            if (bracket > 0 && part.EndsWith(']', StringComparison.Ordinal) && int.TryParse(part.AsSpan(bracket + 1, part.Length - bracket - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                names.Add(part[..bracket]);
                indexes.Add(index);
            }
            else
            {
                names.Add(part);
                indexes.Add(0);
            }
        }

        return (names, indexes);
    }

    /// <summary>Reads the fields and the exclusion groups of a template, by the names of their containers.</summary>
    private static Dictionary<string, TemplateField> ReadTemplate(XElement template)
    {
        var result = new Dictionary<string, TemplateField>(StringComparer.Ordinal);
        var root = new Scope(FromRecord: false, []);
        Walk(template, [], root, depth: 0);
        return result;

        void Walk(XElement container, List<string> names, Scope? scope, int depth)
        {
            if (depth > MaxDepth)
                return;

            foreach (var child in container.Elements())
            {
                if (result.Count >= MaxTemplateFields)
                    return;

                var localName = child.Name.LocalName;
                var name = child.Attribute("name")?.Value;
                switch (localName)
                {
                    case "subform":
                        {
                            List<string> childNames = [.. names, name ?? "#subform"];
                            var (match, reference) = GetBinding(child);
                            var childScope = match switch
                            {
                                _ when scope is null => null,
                                "none" => scope,
                                "dataRef" => Resolve(reference, scope),
                                _ when name is null => scope,

                                // A name that is not an XML name cannot name a data node: the fields of the subform are skipped
                                _ when !PdfXfaPath.IsName(name) => null,
                                _ => scope.Add(name, childNames.Count - 1),
                            };
                            Walk(child, childNames, childScope, depth + 1);
                            break;
                        }

                    case "pageSet" or "pageArea":
                        // The fields of the master pages are named after them, and their data is in the scope of the form
                        Walk(child, [.. names, name ?? "#" + localName], scope, depth + 1);
                        break;

                    case "subformSet" or "area":
                        Walk(child, names, scope, depth + 1);
                        break;

                    case "field" or "exclGroup":
                        {
                            List<string> fieldNames = [.. names, name ?? "#" + localName];
                            var key = string.Join('.', fieldNames);
                            if (result.ContainsKey(key))
                                break;

                            var (match, reference) = GetBinding(child);
                            string? reason;
                            Scope? path = null;
                            switch (match)
                            {
                                case "none":
                                    reason = "The XFA field is not bound to data";
                                    break;
                                case "global":
                                    reason = "The XFA field has a global binding: its data is shared by the fields of its name, which is not written";
                                    break;
                                case "dataRef":
                                    path = scope is null ? null : Resolve(reference, scope);
                                    reason = path is null ? "The data binding of the XFA field is not a path of names" : null;
                                    break;
                                default:
                                    path = scope?.Add(name ?? "", fieldNames.Count - 1);
                                    reason = scope is null ? "The data binding of a subform of the XFA field is not a path of names" : name is null ? "The XFA field has no name" : !PdfXfaPath.IsName(name) ? "The name of the XFA field is not an XML name: it cannot name a data node" : null;
                                    break;
                            }

                            result[key] = new TemplateField(reason is null ? path : null, reason, IsRichText(child), GetItems(child));
                            break;
                        }
                }
            }
        }
    }

    /// <summary>Gets the <c>match</c> and <c>ref</c> attributes of the <c>bind</c> element of a container.</summary>
    private static (string? Match, string? Reference) GetBinding(XElement container)
    {
        var bind = container.Elements().FirstOrDefault(element => element.Name.LocalName == "bind");
        return (bind?.Attribute("match")?.Value, bind?.Attribute("ref")?.Value);
    }

    /// <summary>Resolves the reference of a <c>dataRef</c> binding: a path of names from the scope (<c>$.</c> or none), from the record (<c>$record.</c>) or from the data (<c>$data.</c>).</summary>
    private static Scope? Resolve(string? reference, Scope scope)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        reference = reference.Trim();
        if (reference.StartsWith("$record", StringComparison.Ordinal) || reference.StartsWith("$data", StringComparison.Ordinal) || reference.StartsWith("xfa.", StringComparison.Ordinal))
        {
            if (!PdfXfaPath.TryParse(reference, out var absolute, out _) || (absolute.Segments.Count == 0 && !absolute.FromRecord))
                return null;

            return new Scope(absolute.FromRecord, [.. absolute.Segments.Select(segment => new Segment(segment.Name, -1, segment.Index))]);
        }

        if (reference == "$")
            return scope;

        if (reference.StartsWith("$.", StringComparison.Ordinal))
        {
            reference = reference[2..];
        }

        if (!PdfXfaPath.TryParse(reference, out var relative, out _) || relative.FromRecord)
            return null;

        return new Scope(scope.FromRecord, [.. scope.Segments, .. relative.Segments.Select(segment => new Segment(segment.Name, -1, segment.Index))]);
    }

    /// <summary>Gets a value indicating whether the value of a field is rich text: an <c>exData</c> value of the <c>text/html</c> content type.</summary>
    private static bool IsRichText(XElement field)
    {
        var value = field.Elements().FirstOrDefault(element => element.Name.LocalName == "value");
        return value?.Elements().Any(element => element.Name.LocalName == "exData" && element.Attribute("contentType")?.Value == "text/html") is true;
    }

    /// <summary>Gets the values of the first <c>items</c> element of a field: the on, off and neutral values of a check button.</summary>
    private static List<string> GetItems(XElement field)
    {
        var items = field.Elements().FirstOrDefault(element => element.Name.LocalName == "items");
        return items is null ? [] : [.. items.Elements().Select(element => element.Value)];
    }

    /// <summary>A part of the data path of a field: its name and index, or the part of the name of the field whose index it takes (<see cref="NamePart"/>, or -1).</summary>
    private sealed record Segment(string Name, int NamePart, int Index);

    private sealed record Scope(bool FromRecord, IReadOnlyList<Segment> Segments)
    {
        public Scope Add(string name, int namePart) => this with { Segments = [.. Segments, new Segment(name, namePart, 0)] };
    }

    private sealed record TemplateField(Scope? Path, string? SkipReason, bool IsRichText, List<string> Items);
}
