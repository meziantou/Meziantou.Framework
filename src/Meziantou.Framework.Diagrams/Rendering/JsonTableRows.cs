using System.Text.Json;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Flattens a JSON object into rows of paths and values, as the JSON tables of the use case diagrams of Mermaid. The path
/// is on each row, so the number of rows and the length of a path are limited.
/// </summary>
internal sealed class JsonTableRows
{
    internal const int MaxRows = 1_000;
    internal const int MaxPathLength = 200;

    private const char Ellipsis = '\u2026';

    // The start of a long path, then its end, which tells the rows apart
    private const int ShortenedStartLength = 60;

    private readonly List<(string Key, string Value)> _rows = [];
    private int _skippedRows;

    private JsonTableRows()
    {
    }

    public static List<(string Key, string Value)> Create(string json)
    {
        var rows = new JsonTableRows();
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            rows.Add(document.RootElement, string.Empty);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // The data is validated when it is set; a table without rows is drawn otherwise
        }

        if (rows._skippedRows > 0)
        {
            rows._rows.Add((Ellipsis.ToString(), "+" + rows._skippedRows.ToString(System.Globalization.CultureInfo.InvariantCulture) + " more"));
        }

        return rows._rows;
    }

    private void AddRow(string path, string value)
    {
        if (_rows.Count < MaxRows)
        {
            _rows.Add((path, value));
        }
        else
        {
            _skippedRows++;
        }
    }

    /// <summary>Replaces the middle of a long path by an ellipsis.</summary>
    private static string Shorten(string path)
    {
        if (path.Length <= MaxPathLength)
            return path;

        var startLength = path.IndexOf(Ellipsis, StringComparison.Ordinal) is > 0 and < ShortenedStartLength and var index ? index : ShortenedStartLength;
        var end = path.Length - (MaxPathLength - startLength - 1);
        if (char.IsHighSurrogate(path[startLength - 1]))
        {
            startLength--;
        }

        if (char.IsLowSurrogate(path[end]))
        {
            end++;
        }

        return string.Concat(path.AsSpan(0, startLength), [Ellipsis], path.AsSpan(end));
    }

    private void Add(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    // A repeated property keeps its first position and its last value
                    var order = new List<string>();
                    var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!values.ContainsKey(property.Name))
                        {
                            order.Add(property.Name);
                        }

                        values[property.Name] = property.Value;
                    }

                    if (order.Count is 0)
                    {
                        AddRow(path, "{}");
                        return;
                    }

                    foreach (var name in order)
                    {
                        Add(values[name], Shorten(path.Length is 0 ? name : path + "." + name));
                    }

                    break;
                }

            case JsonValueKind.Array:
                {
                    var index = 0;
                    var first = true;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        {
                            Add(item, Shorten(path + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]"));
                        }
                        else
                        {
                            // The values of an array of scalars are listed under its name
                            AddRow(first ? path : string.Empty, Format(item));
                        }

                        first = false;
                        index++;
                    }

                    if (index is 0)
                    {
                        AddRow(path, "[]");
                    }

                    break;
                }

            default:
                AddRow(path, Format(element));
                break;
        }
    }

    private static string Format(JsonElement element) => element.ValueKind is JsonValueKind.String ? element.GetString() ?? string.Empty : element.GetRawText();
}
