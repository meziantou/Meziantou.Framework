using System.Text.Json;

namespace Meziantou.Framework.AtlassianDataFormat;

internal static class AdfJsonReader
{
    public static AdfDocument ReadDocument(JsonElement element)
    {
        try
        {
            return ReadDocumentCore(element);
        }
        catch (InvalidOperationException ex)
        {
            // The value kinds are checked before the values are read, so this is a string with an escaped unpaired
            // surrogate ("\ud800"), which is valid JSON but not text: a string the reader reads, or one of a value it keeps
            // to write it back (CloneWritable)
            throw new AdfException("The document has a string that is not valid UTF-16", ex);
        }
    }

    private static AdfDocument ReadDocumentCore(JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Object)
            throw new AdfException("The root of an ADF document must be a JSON object");

        if (!element.TryGetProperty("type"u8, out var type) || type.ValueKind is not JsonValueKind.String || type.GetString() != "doc")
            throw new AdfException("The root of an ADF document must have a 'type' property set to 'doc'");

        var version = 1;
        if (element.TryGetProperty("version"u8, out var versionElement) && versionElement.TryGetInt32(out var parsedVersion))
        {
            version = parsedVersion;
        }

        return new AdfDocument
        {
            Version = version,
            Content = ReadNodes(element),
        };
    }

    private static List<AdfNode> ReadNodes(JsonElement parent)
    {
        if (!parent.TryGetProperty("content"u8, out var content) || content.ValueKind is not JsonValueKind.Array)
            return [];

        var length = content.GetArrayLength();
        if (length == 0)
            return [];

        var result = new List<AdfNode>(length);
        foreach (var child in content.EnumerateArray())
        {
            if (child.ValueKind is JsonValueKind.Object)
            {
                result.Add(ReadNode(child));
            }
        }

        return result;
    }

    public static AdfNode ReadNode(JsonElement element)
    {
        var typeName = element.TryGetProperty("type"u8, out var type) && type.ValueKind is JsonValueKind.String
            ? type.GetString()
            : null;

        var attrs = element.TryGetProperty("attrs"u8, out var a) && a.ValueKind is JsonValueKind.Object ? a : default;
        var node = Create(typeName, element, attrs);
        return node;
    }

    private static AdfNode Create(string? typeName, JsonElement element, JsonElement attrs)
    {
        var localId = attrs.AttrString("localId"u8);
        var marks = ReadMarks(element);

        return typeName switch
        {
            "paragraph" => new AdfParagraph { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "heading" => new AdfHeading { Level = attrs.AttrInt32("level"u8) ?? 1, LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "blockquote" => new AdfBlockquote { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "codeBlock" => new AdfCodeBlock { Language = attrs.AttrString("language"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "rule" => new AdfRule { LocalId = localId, Marks = marks },
            "bulletList" => new AdfBulletList { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "orderedList" => new AdfOrderedList { Order = attrs.AttrInt32("order"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "listItem" => new AdfListItem { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "panel" => new AdfPanel
            {
                PanelType = ParsePanelType(attrs.AttrString("panelType"u8)),
                PanelIcon = attrs.AttrString("panelIcon"u8),
                PanelIconId = attrs.AttrString("panelIconId"u8),
                PanelIconText = attrs.AttrString("panelIconText"u8),
                PanelColor = attrs.AttrString("panelColor"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "table" => new AdfTable
            {
                IsNumberColumnEnabled = attrs.AttrBoolean("isNumberColumnEnabled"u8),
                Layout = attrs.AttrString("layout"u8),
                Width = attrs.AttrDouble("width"u8),
                DisplayMode = attrs.AttrString("displayMode"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "tableRow" => new AdfTableRow { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "tableCell" => new AdfTableCell
            {
                ColSpan = attrs.AttrInt32("colspan"u8),
                RowSpan = attrs.AttrInt32("rowspan"u8),
                Background = attrs.AttrString("background"u8),
                VerticalAlignment = attrs.AttrString("valign"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "tableHeader" => new AdfTableHeader
            {
                ColSpan = attrs.AttrInt32("colspan"u8),
                RowSpan = attrs.AttrInt32("rowspan"u8),
                Background = attrs.AttrString("background"u8),
                VerticalAlignment = attrs.AttrString("valign"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "expand" => new AdfExpand { Title = attrs.AttrString("title"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "nestedExpand" => new AdfNestedExpand { Title = attrs.AttrString("title"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "taskList" => new AdfTaskList { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "taskItem" => new AdfTaskItem { State = ParseTaskState(attrs.AttrString("state"u8)), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "blockTaskItem" => new AdfBlockTaskItem { State = ParseTaskState(attrs.AttrString("state"u8)), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "decisionList" => new AdfDecisionList { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "decisionItem" => new AdfDecisionItem { State = attrs.AttrString("state"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "mediaGroup" => new AdfMediaGroup { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "mediaSingle" => new AdfMediaSingle
            {
                Layout = attrs.AttrString("layout"u8),
                Width = attrs.AttrDouble("width"u8),
                WidthType = attrs.AttrString("widthType"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "media" => new AdfMedia
            {
                Type = ParseMediaType(attrs.AttrString("type"u8)),
                Id = attrs.AttrString("id"u8),
                Collection = attrs.AttrString("collection"u8),
                Url = attrs.AttrString("url"u8),
                Alt = attrs.AttrString("alt"u8),
                Width = attrs.AttrDouble("width"u8),
                Height = attrs.AttrDouble("height"u8),
                OccurrenceKey = attrs.AttrString("occurrenceKey"u8),
                LocalId = localId,
                Marks = marks,
            },
            "mediaInline" => new AdfMediaInline
            {
                Type = ParseMediaType(attrs.AttrString("type"u8)),
                Id = attrs.AttrString("id"u8),
                Collection = attrs.AttrString("collection"u8),
                Alt = attrs.AttrString("alt"u8),
                Width = attrs.AttrDouble("width"u8),
                Height = attrs.AttrDouble("height"u8),
                OccurrenceKey = attrs.AttrString("occurrenceKey"u8),
                LocalId = localId,
                Marks = marks,
            },
            "caption" => new AdfCaption { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "layoutSection" => new AdfLayoutSection { LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "layoutColumn" => new AdfLayoutColumn { Width = attrs.AttrDouble("width"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "blockCard" => new AdfBlockCard
            {
                Url = attrs.AttrString("url"u8),
                Data = attrs.AttrElement("data"u8),
                Datasource = attrs.AttrElement("datasource"u8),
                Layout = attrs.AttrString("layout"u8),
                Width = attrs.AttrDouble("width"u8),
                LocalId = localId,
                Marks = marks,
            },
            "embedCard" => new AdfEmbedCard
            {
                Url = attrs.AttrString("url"u8) ?? "",
                Layout = attrs.AttrString("layout"u8),
                Width = attrs.AttrDouble("width"u8),
                LocalId = localId,
                Marks = marks,
            },
            "inlineCard" => new AdfInlineCard { Url = attrs.AttrString("url"u8), Data = attrs.AttrElement("data"u8), LocalId = localId, Marks = marks },
            "extension" => new AdfExtension
            {
                ExtensionKey = attrs.AttrString("extensionKey"u8) ?? "",
                ExtensionType = attrs.AttrString("extensionType"u8) ?? "",
                Text = attrs.AttrString("text"u8),
                Layout = attrs.AttrString("layout"u8),
                Parameters = attrs.AttrElement("parameters"u8),
                LocalId = localId,
                Marks = marks,
            },
            "bodiedExtension" => new AdfBodiedExtension
            {
                ExtensionKey = attrs.AttrString("extensionKey"u8) ?? "",
                ExtensionType = attrs.AttrString("extensionType"u8) ?? "",
                Text = attrs.AttrString("text"u8),
                Layout = attrs.AttrString("layout"u8),
                Parameters = attrs.AttrElement("parameters"u8),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
            "inlineExtension" => new AdfInlineExtension
            {
                ExtensionKey = attrs.AttrString("extensionKey"u8) ?? "",
                ExtensionType = attrs.AttrString("extensionType"u8) ?? "",
                Text = attrs.AttrString("text"u8),
                Parameters = attrs.AttrElement("parameters"u8),
                LocalId = localId,
                Marks = marks,
            },
            "syncBlock" => new AdfSyncBlock { ResourceId = attrs.AttrString("resourceId"u8), LocalId = localId, Marks = marks },
            "bodiedSyncBlock" => new AdfBodiedSyncBlock { ResourceId = attrs.AttrString("resourceId"u8), LocalId = localId, Marks = marks, Content = ReadNodes(element) },
            "text" => new AdfText
            {
                Text = element.AttrString("text"u8) ?? "",
                LocalId = localId,
                Marks = marks,
            },
            "hardBreak" => new AdfHardBreak { LocalId = localId, Marks = marks },
            "emoji" => new AdfEmoji
            {
                ShortName = attrs.AttrString("shortName"u8) ?? "",
                Id = attrs.AttrString("id"u8),
                Text = attrs.AttrString("text"u8),
                Fallback = attrs.AttrString("fallback"u8),
                LocalId = localId,
                Marks = marks,
            },
            "mention" => new AdfMention
            {
                Id = attrs.AttrString("id"u8) ?? "",
                Text = attrs.AttrString("text"u8),
                AccessLevel = attrs.AttrString("accessLevel"u8),
                UserType = attrs.AttrString("userType"u8),
                LocalId = localId,
                Marks = marks,
            },
            "date" => new AdfDate { Timestamp = attrs.AttrString("timestamp"u8) ?? "", LocalId = localId, Marks = marks },
            "status" => new AdfStatus { Text = attrs.AttrString("text"u8) ?? "", Color = attrs.AttrString("color"u8), Style = attrs.AttrString("style"u8), LocalId = localId, Marks = marks },
            "placeholder" => new AdfPlaceholder { Text = attrs.AttrString("text"u8) ?? "", LocalId = localId, Marks = marks },
            _ => new AdfUnknownNode
            {
                TypeName = typeName ?? "",
                RawJson = element.CloneWritable(),
                LocalId = localId,
                Marks = marks,
                Content = ReadNodes(element),
            },
        };
    }

    private static List<AdfMark> ReadMarks(JsonElement element)
    {
        if (!element.TryGetProperty("marks"u8, out var marks) || marks.ValueKind is not JsonValueKind.Array)
            return [];

        var length = marks.GetArrayLength();
        if (length == 0)
            return [];

        var result = new List<AdfMark>(length);
        foreach (var mark in marks.EnumerateArray())
        {
            if (mark.ValueKind is JsonValueKind.Object)
            {
                result.Add(ReadMark(mark));
            }
        }

        return result;
    }

    private static AdfMark ReadMark(JsonElement element)
    {
        var typeName = element.TryGetProperty("type"u8, out var type) && type.ValueKind is JsonValueKind.String
            ? type.GetString()
            : null;

        var attrs = element.TryGetProperty("attrs"u8, out var a) && a.ValueKind is JsonValueKind.Object ? a : default;

        return typeName switch
        {
            "strong" => new AdfStrongMark(),
            "em" => new AdfEmphasisMark(),
            "code" => new AdfCodeMark(),
            "strike" => new AdfStrikeMark(),
            "underline" => new AdfUnderlineMark(),
            "subsup" => new AdfSubSupMark { Type = attrs.AttrString("type"u8) is "sub" ? AdfSubSupType.Subscript : AdfSubSupType.Superscript },
            "link" => new AdfLinkMark
            {
                Href = attrs.AttrString("href"u8) ?? "",
                Title = attrs.AttrString("title"u8),
                Id = attrs.AttrString("id"u8),
                Collection = attrs.AttrString("collection"u8),
                OccurrenceKey = attrs.AttrString("occurrenceKey"u8),
            },
            "textColor" => new AdfTextColorMark { Color = attrs.AttrString("color"u8) ?? "" },
            "backgroundColor" => new AdfBackgroundColorMark { Color = attrs.AttrString("color"u8) ?? "" },
            "alignment" => new AdfAlignmentMark { Align = attrs.AttrString("align"u8) ?? "" },
            "indentation" => new AdfIndentationMark { Level = attrs.AttrInt32("level"u8) ?? 1 },
            "annotation" => new AdfAnnotationMark { Id = attrs.AttrString("id"u8) ?? "", AnnotationType = attrs.AttrString("annotationType"u8) },
            "border" => new AdfBorderMark { Size = attrs.AttrInt32("size"u8) ?? 1, Color = attrs.AttrString("color"u8) },
            "breakout" => new AdfBreakoutMark { Mode = attrs.AttrString("mode"u8) ?? "", Width = attrs.AttrDouble("width"u8) },
            "fontSize" => new AdfFontSizeMark { FontSize = attrs.AttrString("fontSize"u8) ?? "" },
            "dataConsumer" => new AdfDataConsumerMark { Sources = attrs.AttrStrings("sources"u8) },
            "fragment" => new AdfFragmentMark { LocalId = attrs.AttrString("localId"u8) ?? "", Name = attrs.AttrString("name"u8) },
            _ => new AdfUnknownMark { TypeName = typeName ?? "", RawJson = element.CloneWritable() },
        };
    }

    private static AdfPanelType ParsePanelType(string? value) => value switch
    {
        "info" => AdfPanelType.Info,
        "note" => AdfPanelType.Note,
        "tip" => AdfPanelType.Tip,
        "warning" => AdfPanelType.Warning,
        "error" => AdfPanelType.Error,
        "success" => AdfPanelType.Success,
        "custom" => AdfPanelType.Custom,
        _ => AdfPanelType.Unknown,
    };

    private static AdfTaskState ParseTaskState(string? value) => value is "DONE" ? AdfTaskState.Done : AdfTaskState.ToDo;

    private static AdfMediaType ParseMediaType(string? value) => value switch
    {
        "file" => AdfMediaType.File,
        "link" => AdfMediaType.Link,
        "external" => AdfMediaType.External,
        "image" => AdfMediaType.Image,
        _ => AdfMediaType.Unknown,
    };
}
