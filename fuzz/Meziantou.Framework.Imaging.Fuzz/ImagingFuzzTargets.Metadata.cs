using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The metadata of GIF and PNG files, the language tags, and the color labels of the save-time metadata policy.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] MetadataTokens => ["\0", "\u0001", "1", "\u0002", "iTXt", "tEXt", "pHYs", "Comment", "Title", "XML:com.adobe.xmp", "en", "fr-CA", "x-private"];

    private static string[] LanguageTagTokens => ["-", "en", "x", "i-", "a-", "Latn", "US", "419", "1901", "en-GB-oed", "sgn-BE-FR", "zh-min-nan", "abcdefgh"];

    // RFC 5646, section 2.1, as it is written
    [GeneratedRegex("^(?:(?:[a-z]{2,3}(?:-[a-z]{3}(?:-[a-z]{3}){0,2})?|[a-z]{4}|[a-z]{5,8})(?:-[a-z]{4})?(?:-(?:[a-z]{2}|[0-9]{3}))?(?:-(?:[a-z0-9]{5,8}|[0-9][a-z0-9]{3}))*(?:-[0-9a-wy-z](?:-[a-z0-9]{2,8})+)*(?:-x(?:-[a-z0-9]{1,8})+)?|x(?:-[a-z0-9]{1,8})+|en-gb-oed|i-(?:ami|bnn|default|enochian|hak|klingon|lux|mingo|navajo|pwn|tao|tay|tsu)|sgn-be-fr|sgn-be-nl|sgn-ch-de)\\z", RegexOptions.NonBacktracking)]
    private static partial Regex LanguageTagRegex();

    /// <summary>
    /// Whether a language tag is well-formed: the answer is the one of the ABNF of RFC 5646, and a tag that is a valid one of a
    /// PNG text entry round-trips.
    /// </summary>
    [FuzzTarget("imaging-language-tag")]
    [FuzzSeedSource(nameof(GetLanguageTagSeeds))]
    [FuzzDictionary(nameof(LanguageTagTokens))]
    internal static void LanguageTagTarget(string tag)
    {
        // The case of ASCII letters only: the Kelvin sign is not a K
        var lower = string.Create(tag.Length, tag, (span, value) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = char.IsAsciiLetterUpper(value[i]) ? (char)(value[i] | 0x20) : value[i];
            }
        });
        FuzzAssert.Equal(LanguageTagRegex().IsMatch(lower), LanguageTagSyntax.IsWellFormed(tag), "Whether the language tag is well-formed");

        using var image = new Image<Gray8>(1, 1);
        var entry = new ImageTextEntry("Title", "text", tag);
        image.Metadata.TextEntries.Add(entry);
        byte[]? png = null;
        var saved = Catch(() => png = Save(image, new PngEncoder()));
        if (png is null)
        {
            FuzzAssert.True(saved.Exception is UnsupportedImageFeatureException, "The text entry is rejected for another reason: " + saved.Exception?.Message);
            FuzzAssert.False(tag.Length == 0 || LanguageTagSyntax.IsWellFormed(tag), "A well-formed language tag is rejected");
            return;
        }

        using var decoded = Image.Load(png);
        FuzzAssert.Equal(1, decoded.Metadata.TextEntries.Count, "The number of text entries");
        FuzzAssert.Equal(entry, decoded.Metadata.TextEntries[0], "The text entry");
    }

    /// <summary>
    /// The metadata of a GIF or a PNG file. The input is a byte of options, then the bytes of the fields: the pixel aspect ratio,
    /// the packed field of the Graphic Control Extension and the sub-blocks of a comment of a GIF file; the <c>pHYs</c> chunk and
    /// a text chunk of a PNG file. What is read from the file is written back, and read again the same.
    /// </summary>
    [FuzzTarget("imaging-metadata")]
    [FuzzSeedSource(nameof(GetMetadataSeeds))]
    [FuzzDictionary(nameof(MetadataTokens))]
    internal static void MetadataTarget(byte isGifByte, ReadOnlySpan<byte> data)
    {
        var isGif = (isGifByte & 1) == 0;
        var file = isGif ? CreateGif(ref data, out var aspect, out var packed, out var comment) : CreateMetadataPng(ref data, out aspect, out packed, out comment);
        Image? loaded = null;
        var result = Catch(() => loaded = Image.Load(file));
        if (loaded is null)
        {
            FuzzAssert.True(result.Exception is InvalidImageContentException or UnsupportedImageFeatureException, "Loading fails with another exception: " + result.Exception);
            return;
        }

        using var image = loaded;
        var info = Image.Identify(file, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        FuzzAssert.Equal(info.Metadata.PixelAspectRatio, image.Metadata.PixelAspectRatio, "The pixel aspect ratio of the identification");
        FuzzAssert.True(info.Metadata.TextEntries.SequenceEqual(image.Metadata.TextEntries), "The text entries of the identification");
        if (isGif)
        {
            FuzzAssert.Equal(aspect == 0 ? null : (aspect + 15) / 64.0, image.Metadata.PixelAspectRatio?.Ratio, "The pixel aspect ratio");
            FuzzAssert.Equal((packed & 2) != 0, image.Frames[0].Metadata.WaitsForUserInput, "The user input flag");
            FuzzAssert.Equal(comment, image.Metadata.TextEntries[0].Value, "The comment");
        }
        else
        {
            FuzzAssert.False(image.Metadata.PixelAspectRatio is not null && image.Metadata.Resolution is not null, "One pHYs chunk gives a resolution and a pixel aspect ratio");
        }

        byte[]? saved = null;
        result = Catch(() => saved = Save(image, isGif ? new GifEncoder() : new PngEncoder()));
        if (saved is null)
        {
            // A GIF file only has metadata that a GIF file stores; a PNG file can have densities that violate the specification,
            // while its text is repaired when it is read
            FuzzAssert.True(!isGif && result.Exception is UnsupportedImageFeatureException, "Saving fails: " + result.Exception);
            saved = Save(image, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
            using var partial = Image.Load(saved);
            FuzzAssert.True(image.Metadata.TextEntries.SequenceEqual(partial.Metadata.TextEntries), "A text entry of a PNG file cannot be written: " + result.Exception);
            return;
        }

        using var reloaded = Image.Load(saved);
        FuzzAssert.Equal(image.Metadata.PixelAspectRatio?.Ratio, reloaded.Metadata.PixelAspectRatio?.Ratio, "The pixel aspect ratio read again");

        // The terms that do not fit the fields of a pHYs chunk are written in lowest terms
        if (image.Metadata.PixelAspectRatio is { HorizontalSpacing: <= int.MaxValue, VerticalSpacing: <= int.MaxValue } ratio)
        {
            FuzzAssert.Equal(ratio, reloaded.Metadata.PixelAspectRatio, "The terms of the pixel aspect ratio read again");
        }

        FuzzAssert.Equal(image.Metadata.Resolution, reloaded.Metadata.Resolution, "The resolution read again");
        FuzzAssert.True(image.Metadata.TextEntries.SequenceEqual(reloaded.Metadata.TextEntries), "The text entries read again");
        FuzzAssert.Equal(image.Metadata.XmpProfile is null, reloaded.Metadata.XmpProfile is null, "The XMP packet read again");
        FuzzAssert.Equal(image.Frames[0].Metadata.WaitsForUserInput, reloaded.Frames[0].Metadata.WaitsForUserInput, "The user input flag read again");
        FuzzAssert.Equal(image.Frames[0].Metadata.Duration, reloaded.Frames[0].Metadata.Duration, "The duration read again");
    }

    private static byte[] CreateGif(ref ReadOnlySpan<byte> data, out byte aspect, out byte packed, out string comment)
    {
        aspect = FuzzReader.ReadByte(ref data);
        packed = FuzzReader.ReadByte(ref data);
        var delay = FuzzReader.ReadByte(ref data);
        var blockSize = Math.Max(1, (int)FuzzReader.ReadByte(ref data));
        comment = System.Text.Encoding.Latin1.GetString(data);
        using var file = new MemoryStream();
        file.Write([.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, aspect, 0, 0, 0, 255, 255, 255, 0x21, 0xFE]);
        for (; !data.IsEmpty; data = data[Math.Min(blockSize, data.Length)..])
        {
            var block = data[..Math.Min(blockSize, data.Length)];
            file.WriteByte((byte)block.Length);
            file.Write(block);
        }

        // A pixel of index 0: a clear code, the index and the end code, of 3 bits each
        file.Write([0, 0x21, 0xF9, 4, packed, delay, 0, 1, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0, 0x3B]);
        return file.ToArray();
    }

    private static byte[] CreateMetadataPng(ref ReadOnlySpan<byte> data, out byte aspect, out byte packed, out string comment)
    {
        (aspect, packed, comment) = (0, 0, "");
        var phys = new byte[9];
        for (var i = 0; i < phys.Length; i++)
        {
            phys[i] = FuzzReader.ReadByte(ref data);
        }

        var type = (FuzzReader.ReadByte(ref data) & 1) == 0 ? "iTXt"u8 : "tEXt"u8;
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(file, "IHDR"u8, [0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0]);
        WriteChunk(file, "pHYs"u8, phys);
        WriteChunk(file, type, data);

        // A stored block of two bytes (no filter, black), and their Adler-32
        WriteChunk(file, "IDAT"u8, [0x78, 0x01, 1, 2, 0, 0xFD, 0xFF, 0, 0, 0, 2, 0, 1]);
        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    /// <summary>
    /// The color labels of the save-time metadata policy. The input is a byte of format, of pixel format, of label, and the two code
    /// points of a CICP description. A strict save that accepts them writes the same color space: the primaries and the transfer
    /// function of the description, those the label completes when they are unspecified, and those of the label without description.
    /// </summary>
    [FuzzTarget("imaging-color-label")]
    [FuzzSeedSource(nameof(GetColorLabelSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ColorLabelTarget(ReadOnlySpan<byte> data)
    {
        var format = FuzzReader.Pick(Enum.GetValues<ImageFormat>(), FuzzReader.ReadByte(ref data));
        var pixelFormat = FuzzReader.Pick(Formats, FuzzReader.ReadByte(ref data));
        var options = FuzzReader.ReadByte(ref data);
        var metadata = new ImageMetadata { TransferFunction = (options & 1) == 0 ? ColorTransferFunction.Srgb : ColorTransferFunction.Linear };
        if ((options & 2) == 0)
        {
            metadata.Cicp = new CicpColorDescription(FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), (options & 4) == 0);
        }

        MetadataWritePlan? plan = null;
        var result = Catch(() => plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, new Size(1, 1), pixelFormat));
        _ = MetadataWritePlan.Create(metadata, format, MetadataHandling.DiscardUnsupported, new Size(1, 1), pixelFormat);
        if (plan is null)
        {
            FuzzAssert.True(result.Exception is UnsupportedImageFeatureException, "The labels are rejected for another reason: " + result.Exception);
            return;
        }

        FuzzAssert.Equal(GetColorSpace(metadata.Cicp, metadata.TransferFunction), GetColorSpace(plan.Cicp, plan.TransferFunction), $"The color space of a {format} file of {pixelFormat} pixels");

        static (int Primaries, int Transfer) GetColorSpace(CicpColorDescription? cicp, ColorTransferFunction label)
        {
            var primaries = cicp?.ColorPrimaries is null or 2 ? 1 : cicp.ColorPrimaries;
            var transfer = cicp?.TransferCharacteristics is null or 2 ? (label == ColorTransferFunction.Linear ? 8 : 13) : cicp.TransferCharacteristics;
            return (primaries, transfer);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMetadataSeeds()
    {
        yield return ("gif-aspect", [0, 113, 0, 0, 255, .. "comment"u8]);
        yield return ("gif-square", [0, 49, 0, 10, 1, .. "comment"u8]);
        yield return ("gif-user-input", [0, 0, 0b0000_0110, 0, 2, .. "café"u8]);
        yield return ("gif-user-input-delay", [0, 255, 0b0000_0010, 10, 255, .. new byte[600]]);
        yield return ("gif-no-comment", [0, 1, 0, 0, 1]);
        yield return ("png-aspect", [1, 0, 0, 3, 0xE8, 0, 0, 7, 0xD0, 0, 0, .. "Title\0\0\0en\0Titre\0text"u8]);
        yield return ("png-resolution", [1, 0, 0, 0x0E, 0xC4, 0, 0, 0x0B, 0x13, 1, 1, .. "Title\0text"u8]);
        yield return ("png-no-density", [1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, .. "Title\0\0\0en--US\0\0text"u8]);
        yield return ("png-large-density", [1, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 1, 0, 0, .. "Title\0\0\0\0\0text"u8]);
        yield return ("png-text-nul", [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, .. "Software\0ImageReady\0"u8]);
        yield return ("png-text-keyword", [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, .. " Two  \t words \0text"u8]);
        yield return ("png-text-xmp-keyword", [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, .. "XML:com.adobe.xmp\0text"u8]);
        yield return ("png-xmp", [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, .. "XML:com.adobe.xmp\0\0\0en\0label\0<x/>"u8]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLanguageTagSeeds()
    {
        foreach (var tag in new[] { "en", "en-GB", "es-419", "zh-Hans-CN", "ar-AE-u-nu-latn", "x-private", "i-klingon", "EN-gb-oed", "zh-min-nan", "de-CH-1901", "qaa-Qaaa-QM-x-southern", "en-a-myext-b-another", "abcdefgh", "en--US", "-en", "en-", "en_US", "abcdefghi", "en-a", "x", "K-en", "" })
        {
            yield return FuzzSeed.FromText(tag.Length == 0 ? "empty" : string.Concat(tag.Where(char.IsAsciiLetterOrDigit)) + tag.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), tag);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetColorLabelSeeds()
    {
        // Every format, integer and floating-point samples, with the linear and the sRGB labels and descriptions
        for (byte format = 0; format < Enum.GetValues<ImageFormat>().Length; format++)
        {
            foreach (var pixelFormat in new byte[] { 0, 6 })
            {
                foreach (var label in new byte[] { 0, 1 })
                {
                    yield return ($"label-{format}-{pixelFormat}-{label}", [format, pixelFormat, (byte)(label | 2)]);
                    foreach (var (primaries, transfer) in new (byte, byte)[] { (1, 8), (2, 8), (9, 8), (12, 8), (1, 13), (2, 2), (9, 2), (9, 16), (1, 1) })
                    {
                        yield return ($"cicp-{format}-{pixelFormat}-{label}-{primaries}-{transfer}", [format, pixelFormat, label, primaries, transfer, 0]);
                    }
                }
            }
        }
    }

    private static string[] XmpTokens =>
    [
        "<", ">", "/>", "</", "=\"", "\"", "'", "\r\n", "\uFEFF", "<![CDATA[", "]]>", "<!--", "-->", "&gt;", "rdf:RDF", "rdf:Description", "rdf:Seq", "rdf:li", "rdf:parseType=\"Resource\"",
        "tiff:Orientation", "tiff:ImageWidth", "tiff:ImageLength", "exif:PixelXDimension", "exif:PixelYDimension", "hdrgm:Version", "Container:Directory", "Container:Item", "Item:Semantic", "GainMap", "6",
    ];

    /// <summary>
    /// The properties of an XMP packet that a save changes: the packet is the one that an XML document gives once its
    /// properties are edited, the other bytes stay as they are, and a second save changes nothing.
    /// </summary>
    [FuzzTarget("imaging-xmp-reconcile")]
    [FuzzSeedSource(nameof(GetXmpSeeds))]
    [FuzzDictionary(nameof(XmpTokens))]
    internal static void XmpReconcileTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || !System.Text.Unicode.Utf8.IsValid(data))
            return;

        var profile = new XmpProfile(new MetadataBlob(data));
        var result = XmpPacketReconciler.Reconcile(profile, ExifOrientation.LeftBottom, new Size(12, 345));
        FuzzAssert.True(ReferenceEquals(result, XmpPacketReconciler.Reconcile(result, ExifOrientation.LeftBottom, new Size(12, 345))), "A second save changes the packet");
        var withoutSize = XmpPacketReconciler.Reconcile(profile, ExifOrientation.LeftBottom, size: null);
        FuzzAssert.True(result.Data.Span.SequenceEqual(XmpPacketReconciler.Reconcile(withoutSize, ExifOrientation.LeftBottom, new Size(12, 345)).Data.Span), "Changing the orientation, then the dimensions, gives another packet");
        if (LoadXmp(data) is not { } expected)
        {
            FuzzAssert.True(ReferenceEquals(profile, result), "A packet that is not well-formed is changed");
            return;
        }

        // XmlDocument takes a character reference far above U+10FFFF for another character, instead of rejecting the packet
        if (ReferenceEquals(profile, result) && HasReferenceAboveTheLastCharacter(System.Text.Encoding.UTF8.GetString(data)))
            return;

        // A value with elements inside is no value, whatever the text around them is
        if (expected.GetElementsByTagName("Semantic", "http://ns.google.com/photos/1.0/container/item/").Cast<System.Xml.XmlElement>().Any(static element => element.ChildNodes.OfType<System.Xml.XmlElement>().Any()))
            return;

        EditXmp(expected.DocumentElement!);
        string text;
        try
        {
            text = GetText(expected);
        }
        catch (ArgumentException)
        {
            // XmlDocument reads an element whose prefix is xmlns, and cannot write it
            return;
        }

        var actual = LoadXmp(result.Data.Span);
        FuzzAssert.True(actual is not null, "The changed packet is not well-formed");
        FuzzAssert.Equal(text, GetText(actual), "The properties of the packet");

        // Two line breaks around a removed property can become a single one (a carriage return and a line feed)
        static string GetText(System.Xml.XmlDocument document) => EmptyLines().Replace(document.OuterXml, "\n");
    }

    [GeneratedRegex("\n+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex EmptyLines();

    private static System.Xml.XmlDocument? LoadXmp(ReadOnlySpan<byte> data)
    {
        try
        {
            // A single byte order mark is not part of the document: after it, U+FEFF is a character before the root element, which is not well-formed
            var packet = System.Text.Encoding.UTF8.GetString(data);
            using var text = new StringReader(packet is ['\uFEFF', ..] ? packet[1..] : packet);
            using var reader = System.Xml.XmlReader.Create(text, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            var document = new System.Xml.XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            document.Load(reader);
            return document;
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or ArgumentException)
        {
            // XmlDocument checks the version of the declaration, whose end XmlReader ignores
            return null;
        }
    }

    // The properties of the gain map are the ones of the whole packet
    private static void EditXmp(System.Xml.XmlElement root)
    {
        var properties = new List<System.Xml.XmlNode>();
        AddXmpProperties(root, properties);
        const string Container = "http://ns.google.com/photos/1.0/container/";
        const string Item = "http://ns.google.com/photos/1.0/container/item/";
        var listsGainMap = properties.OfType<System.Xml.XmlElement>().Where(static property => property is { LocalName: "Directory", NamespaceURI: Container })
            .SelectMany(static directory => directory.SelectNodes(".//*")!.Cast<System.Xml.XmlElement>())
            .Any(static element => element.GetAttribute("Semantic", Item) is "GainMap" || (element is { LocalName: "Semantic", NamespaceURI: Item } && element.ChildNodes.OfType<System.Xml.XmlCharacterData>().Any(static text => text is not System.Xml.XmlComment && text.Value!.Trim() is "GainMap")));
        foreach (var property in properties)
        {
            if (listsGainMap && property.NamespaceURI is ("http://ns.adobe.com/hdr-gain-map/1.0/" or Container or Item))
            {
                if (property is System.Xml.XmlAttribute attribute)
                {
                    attribute.OwnerElement!.Attributes.Remove(attribute);
                }
                else
                {
                    property.ParentNode!.RemoveChild(property);
                }
            }
        }

        foreach (var property in properties)
        {
            var value = (property.NamespaceURI, property.LocalName) switch
            {
                ("http://ns.adobe.com/tiff/1.0/", "Orientation") => "8",
                ("http://ns.adobe.com/tiff/1.0/", "ImageWidth") or ("http://ns.adobe.com/exif/1.0/", "PixelXDimension") => "12",
                ("http://ns.adobe.com/tiff/1.0/", "ImageLength") or ("http://ns.adobe.com/exif/1.0/", "PixelYDimension") => "345",
                _ => null,
            };
            if (value is not null && property is not System.Xml.XmlElement { IsEmpty: true } && !property.ChildNodes.OfType<System.Xml.XmlElement>().Any() && property.InnerText.Trim() != value)
            {
                property.InnerText = value;
            }
        }
    }

    private static void AddXmpProperties(System.Xml.XmlElement element, List<System.Xml.XmlNode> properties)
    {
        const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        if (element is not { LocalName: "RDF", NamespaceURI: Rdf })
        {
            foreach (var child in element.ChildNodes.OfType<System.Xml.XmlElement>().ToList())
            {
                AddXmpProperties(child, properties);
            }

            return;
        }

        foreach (var description in element.ChildNodes.OfType<System.Xml.XmlElement>().Where(static child => child is { LocalName: "Description", NamespaceURI: Rdf }))
        {
            properties.AddRange(description.Attributes.Cast<System.Xml.XmlNode>());
            properties.AddRange(description.ChildNodes.OfType<System.Xml.XmlElement>());
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXmpSeeds()
    {
        const string Namespaces = """xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:exif="http://ns.adobe.com/exif/1.0/" """;
        const string GainMapNamespaces = """xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/" xmlns:Container="http://ns.google.com/photos/1.0/container/" xmlns:Item="http://ns.google.com/photos/1.0/container/item/" """;
        yield return ("attributes", Create($"<rdf:Description {Namespaces}tiff:Orientation=\"6\" tiff:ImageWidth = '640' exif:PixelYDimension=\"480\" tiff:Make=\"a > b\"/>"));
        yield return ("elements", Create($"<rdf:Description {Namespaces}>\r\n<tiff:Orientation>6</tiff:Orientation>\r<exif:PixelXDimension title=\">\"> 640 </exif:PixelXDimension></rdf:Description>"));
        yield return ("structures", Create($"<rdf:Description {Namespaces}><tiff:Orientation rdf:parseType=\"Resource\"><rdf:value>6</rdf:value></tiff:Orientation><tiff:ImageWidth><![CDATA[6]]></tiff:ImageWidth><tiff:ImageLength/></rdf:Description>"));
        yield return ("gain-map", Create($"<rdf:Description {Namespaces}{GainMapNamespaces}hdrgm:Version=\"1.0\" tiff:Orientation=\"6\"><Container:Directory><rdf:Seq><rdf:li rdf:parseType=\"Resource\"><Container:Item Item:Semantic=\"GainMap\" Item:Length=\"7\"/></rdf:li></rdf:Seq></Container:Directory><hdrgm:Gamma/></rdf:Description>"));
        yield return ("not-well-formed", Create($"<rdf:Description {Namespaces}tiff:Orientation=\"6\">"));

        static byte[] Create(string description)
            => System.Text.Encoding.UTF8.GetBytes($"\uFEFF<?xpacket begin=\"\uFEFF\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">{description}</rdf:RDF></x:xmpmeta>\n<?xpacket end=\"w\"?>");
    }
}
