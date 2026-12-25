using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private const string FormSecret = "SECRET";

    private static readonly string[] FormDataEncodingTokens =
    [
        "/Encoding /utf_8", "/Encoding /utf_16", "/Encoding /Shift-JIS", "/Encoding /GBK", "/Encoding /BigFive", "/Encoding /UHC", "encoding=\"UTF-16\"",
        "encoding=\"ISO-8859-1\"", "encoding=\"windows-1252\"", "\uFEFF",
    ];

    private static readonly string[] FormValueTokens = ["T name=", "M name=", "C name=", "K name=", "L name=", "\\n", "\\r", "Off", "Yes", "a", "b", "(", ")", "é", "漢", "\U0001F600"];

    /// <summary>
    /// The input is an FDF file or an XFDF file (bit 0 of <paramref name="options"/>), as bytes in the encoding the file
    /// declares. Reading it only throws <see cref="PdfException"/>, and the data read is written to a fixed point.
    /// </summary>
    [FuzzTarget("pdf-form-data-encoding", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetFormDataEncodingSeeds))]
    [FuzzDictionary(nameof(FdfTokens))]
    [FuzzDictionary(nameof(XfdfTokens))]
    [FuzzDictionary(nameof(FormDataEncodingTokens))]
    internal static void FormDataEncoding(byte options, ReadOnlySpan<byte> data)
    {
        PdfFormData formData;
        try
        {
            if ((options & 1) == 0)
            {
                formData = PdfFormData.ParseFdf(data, ReadOptions);
            }
            else
            {
                using var stream = new MemoryStream(data.ToArray());
                formData = PdfFormData.ParseXfdf(stream);
            }
        }
        catch (PdfException)
        {
            return;
        }

        CheckFixedPoint(formData);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormDataEncodingSeeds()
    {
        static byte[] CreateFdf(string encoding, ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
            => [0, .. "%FDF-1.2\n1 0 obj\n<< /FDF << /Encoding /"u8, .. Encoding.ASCII.GetBytes(encoding), .. " /Fields [<< /T <"u8, .. Encoding.ASCII.GetBytes(Convert.ToHexString(name)), .. "> /V <"u8, .. Encoding.ASCII.GetBytes(Convert.ToHexString(value)), .. "> >>] >> >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF"u8];

        yield return ("fdf-utf-8", CreateFdf("utf_8", "nom"u8, "été 漢"u8));
        yield return ("fdf-utf-16", CreateFdf("utf_16", Encoding.BigEndianUnicode.GetBytes("nom"), Encoding.BigEndianUnicode.GetBytes("été 漢")));
        yield return ("fdf-shift-jis", CreateFdf("Shift-JIS", "name"u8, [0x8A, 0xBF, 0x8E, 0x9A]));
        yield return ("fdf-gbk", CreateFdf("GBK", "name"u8, [0xBA, 0xBA, 0xD7, 0xD6]));
        yield return ("fdf-big-five", CreateFdf("BigFive", "name"u8, [0xBA, 0x7E, 0xA6, 0x72]));
        yield return ("fdf-uhc", CreateFdf("UHC", "name"u8, [0xC7, 0xD1, 0xB1, 0xDB]));
        yield return ("fdf-truncated-character", CreateFdf("Shift-JIS", "name"u8, [0x8A]));
        yield return ("fdf-stream-value", [0, .. "%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [<< /T (name) /V 2 0 R >>] >> >>\nendobj\n2 0 obj\n<< /Length 4 >>\nstream\ntext\nendstream\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF"u8]);

        const string Body = "<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields><field name=\"name\"><value>été</value></field></fields></xfdf>";
        yield return ("xfdf-latin-1", [1, .. Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" + Body)]);
        yield return ("xfdf-utf-16", [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Body)]);
        yield return ("xfdf-utf-16-without-mark", [1, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Body)]);
        yield return ("xfdf-utf-8-declared-as-utf-16", [1, .. Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Body)]);
        yield return ("xfdf-utf-8-mark", [1, 0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Body)]);
    }

    /// <summary>
    /// The input is a list of fields, a line for each: the kind (<c>T</c>ext, <c>M</c>ultiline text, <c>C</c>heck box,
    /// <c>K</c> combo box, <c>L</c>ist box), a space, the name, <c>=</c> and the value, where <c>\n</c> and <c>\r</c> are
    /// line breaks. Each field first gets another value: an update of the file does not hold it. The data exported is
    /// imported without an unknown nor a rejected field, and changes no value.
    /// </summary>
    [FuzzTarget("pdf-form-values", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetFormValueSeeds))]
    [FuzzDictionary(nameof(FormValueTokens))]
    internal static void FormValues(byte options, string text)
    {
        if (text.Contains(FormSecret, StringComparison.Ordinal))
            return;

        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        PdfChoiceOption[] choices = [new("a", "First"), new("b", "Second")];
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n').Take(16))
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator < 3 || line[1] != ' ')
                continue;

            var name = line[2..separator];
            var rectangle = new PdfRectangle(10, 10 + (values.Count * 40), 150, 45 + (values.Count * 40));
            try
            {
                switch (line[0])
                {
                    case 'T' or 'M':
                        document.Form.AddTextField(page, name, rectangle, new PdfTextFieldOptions { IsMultiline = line[0] == 'M', FontSize = (options & 2) != 0 ? 0 : 10 });
                        break;
                    case 'C':
                        document.Form.AddCheckBox(page, name, rectangle);
                        break;
                    case 'K':
                        document.Form.AddComboBox(page, name, rectangle, choices);
                        break;
                    case 'L':
                        document.Form.AddListBox(page, name, rectangle, choices);
                        break;
                    default:
                        continue;
                }
            }
            catch (ArgumentException)
            {
                // The name is not valid, or is the name of another field
                continue;
            }

            values.Add(name, line[(separator + 1)..].Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\r", "\r", StringComparison.Ordinal));
        }

        var original = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = (options & 1) != 0 });
        document = PdfDocument.Open(original, ReadOptions);
        foreach (var (name, value) in values)
        {
            var field = document.Form.FindField(name);
            FuzzAssert.True(field is not null, $"The field '{FuzzText.Escape(name)}' is not found");
            try
            {
                switch (field)
                {
                    case PdfTextField:
                        field.Value = FormSecret;
                        field.Value = value;

                        // A text string cannot hold the unpaired surrogates
                        FuzzAssert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value)), field.Value, "The value set does not read back");
                        break;
                    case PdfCheckBoxField:
                        field.Value = value is "" or "Off" ? null : ((PdfCheckBoxField)field).OnValue;
                        break;
                    default:
                        field.Value = value;
                        break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or UnsupportedPdfFeatureException)
            {
                // The value is not an option of the field, or the font has not its characters: the field is emptied
                field.Value = null;
            }
        }

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var saved = output.ToArray();
        FuzzAssert.True(saved.AsSpan().StartsWith(original), "An update changed the original file");
        CheckHoldsNoSecret(saved, [FormSecret]);

        var read = PdfDocument.Open(saved, ReadOptions);
        var before = read.Form.GetFields().Select(field => (field.FullName, field.Value)).ToList();
        foreach (var format in (string[])["object", "FDF"])
        {
            var exported = read.Form.ExportData();
            var result = read.Form.ImportData(format == "FDF" ? PdfFormData.ParseFdf(exported.ToFdf()) : exported);
            FuzzAssert.Equal(0, result.UnknownFields.Count, "A field exported is unknown to the form: " + format);
            FuzzAssert.Equal(0, result.RejectedFields.Count, "A value exported is rejected: " + format + " " + string.Join(", ", result.RejectedFields.Values));
            var after = read.Form.GetFields().Select(field => (field.FullName, field.Value)).ToList();
            FuzzAssert.True(before.Count == after.Count, "The import changed the fields");
            for (var i = 0; i < before.Count; i++)
            {
                FuzzAssert.Equal(before[i].FullName, after[i].FullName, "The import changed the name of a field: " + format);
                FuzzAssert.Equal(before[i].Value ?? "", after[i].Value ?? "", "The import changed a value: " + format);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormValueSeeds()
    {
        yield return FuzzSeed.FromText("fields", [0], "T name=Ada\nM address.street=1 Main Street\\nSpringfield\nC agree=Yes\nK country=a\nL list=b");
        yield return FuzzSeed.FromText("automatic-size", [2], "M notes=The quick brown fox jumps over the lazy dog, then sleeps\\r\\n\\r\\nfor a long time\nT empty=");
        yield return FuzzSeed.FromText("object-streams", [1], "T a.b=1\nT a.c=2\nC a.d=Off\nT a=3\nT a.b=4");
        yield return FuzzSeed.FromText("not-encodable", [0], "T name=漢字\nT é=été\nK country=c");
    }

    /// <summary>
    /// The input describes the fields of a form: an option byte, then three bytes for each field, its parent, its name and
    /// its flags (a widget to redact, a wrong or missing <c>/Parent</c>, a place in <c>/CO</c>, a name that is missing).
    /// A search finds the first field that has the name, before and after the redaction. The fields whose widgets are all
    /// redacted are in no array of the form anymore, and the saved file does not hold their values.
    /// </summary>
    [FuzzTarget("pdf-form-redaction", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetFormRedactionSeeds))]
    internal static void FormRedaction(byte options, ReadOnlySpan<byte> data)
    {
        const int MaxFields = 32;
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var annotations = new PdfArray();
        var topFields = new PdfArray();
        var order = new PdfArray();
        var fields = new List<(PdfDictionary Dictionary, PdfReference Reference, int Parent, bool IsRedacted)>();
        while (data.Length >= 3 && fields.Count < MaxFields)
        {
            var parent = (FuzzReader.ReadByte(ref data) % (fields.Count + 1)) - 1;
            var name = FuzzReader.ReadByte(ref data);
            var flags = FuzzReader.ReadByte(ref data);
            var dictionary = new PdfDictionary { [PdfName.Create("V")] = PdfString.FromText(GetSecret(fields.Count)), [PdfName.Create("FT")] = PdfName.Create("Tx") };
            var reference = document.Objects.Add(dictionary);
            if ((flags & 8) == 0)
            {
                dictionary[PdfName.Create("T")] = PdfString.FromText(((char)('a' + (name % 4))).ToString());
            }

            if ((flags & 4) != 0)
            {
                order.Add(reference);
            }

            if (parent < 0)
            {
                topFields.Add(reference);
            }
            else
            {
                if (fields[parent].Dictionary.Get<PdfArray>(PdfNames.Kids) is not { } kids)
                {
                    fields[parent].Dictionary[PdfNames.Kids] = kids = new PdfArray();
                }

                kids.Add(reference);
                if ((flags & 2) == 0)
                {
                    dictionary[PdfNames.Parent] = fields[parent].Reference;
                }
                else if ((flags & 16) != 0)
                {
                    dictionary[PdfNames.Parent] = fields[(name / 4) % fields.Count].Reference;
                }
            }

            fields.Add((dictionary, reference, parent, (flags & 1) != 0));
        }

        // The fields without kids are widgets, at the left of the page for those to redact
        var isRemoved = new bool[fields.Count];
        for (var i = 0; i < fields.Count; i++)
        {
            var (dictionary, reference, _, isRedacted) = fields[i];
            if (dictionary.ContainsKey(PdfNames.Kids))
                continue;

            isRemoved[i] = isRedacted;
            dictionary[PdfNames.Subtype] = PdfName.Create("Widget");
            dictionary[PdfNames.Rect] = new PdfRectangle(isRedacted ? 10 : 300, 10 + (i * 20), isRedacted ? 50 : 350, 25 + (i * 20)).ToArray();
            annotations.Add(reference);
        }

        page.Dictionary[PdfNames.Annots] = annotations;
        var form = new PdfDictionary { [PdfName.Create("Fields")] = topFields, [PdfName.Create("CO")] = order };
        if ((options & 1) != 0)
        {
            var datasets = new PdfStream();
            datasets.SetData(Encoding.UTF8.GetBytes("<data>" + FormSecret + "</data>"));
            form[PdfName.Create("XFA")] = document.Objects.Add(datasets);
        }

        document.Catalog[PdfName.Create("AcroForm")] = form;
        CheckSearch();

        var hasRedactedWidget = isRemoved.Contains(true);
        page.Redact([new PdfRectangle(0, 0, 100, 842)]);
        CheckSearch();

        // A field is removed with the last of its kids, which come after it
        for (var i = fields.Count - 1; i >= 0; i--)
        {
            if (fields[i].Dictionary.ContainsKey(PdfNames.Subtype))
                continue;

            var index = i;
            isRemoved[i] = Enumerable.Range(0, fields.Count).Where(kid => fields[kid].Parent == index).All(kid => isRemoved[kid]);
        }

        var secrets = Enumerable.Range(0, fields.Count).Where(i => isRemoved[i]).Select(GetSecret).ToList();
        if (hasRedactedWidget && (options & 1) != 0)
        {
            secrets.Add("<data>" + FormSecret);
        }

        if (document.Form.Dictionary?.Get<PdfArray>(PdfName.Create("CO")) is { } remaining)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                FuzzAssert.False(isRemoved[i] && remaining.Contains(fields[i].Reference), $"The field {i} is removed, but it is still in the calculation order");
            }
        }

        CheckHoldsNoSecret(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = (options & 2) != 0 }), secrets);

        static string GetSecret(int index) => string.Create(CultureInfo.InvariantCulture, $"{FormSecret}-{index}-");

        void CheckSearch()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in document.Form.GetFields())
            {
                if (names.Add(field.FullName))
                {
                    var found = document.Form.FindField(field.FullName);
                    FuzzAssert.True(found is not null && found.FullName == field.FullName, $"The field '{field.FullName}' is not found by its name");
                }
            }

            FuzzAssert.True(document.Form.FindField("missing") is null, "A field that is missing is found");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormRedactionSeeds()
    {
        yield return ("one-field", [1, 0, 0, 1 | 4]);
        yield return ("one-of-two-widgets", [1, 0, 0, 4, 1, 0, 1 | 8, 1, 0, 8]);
        yield return ("hierarchy", [2, 0, 0, 4, 1, 1, 4, 2, 2, 1 | 4, 2, 3, 1, 0, 3, 4]);
        yield return ("missing-parents", [1, 0, 0, 0, 1, 1, 2 | 4, 2, 0, 1 | 2 | 8]);
        yield return ("wrong-parents", [0, 0, 0, 0, 0, 1, 0, 1, 4, 1 | 2 | 16, 2, 0, 2 | 16, 2, 5, 1]);
        yield return ("nothing-redacted", [1, 0, 0, 4, 0, 1, 4]);
    }

    /// <summary>
    /// The input describes a name tree: for each node, its parent and flags (without <c>/Limits</c>, sorted keys), then its
    /// keys of one byte. A search finds an entry of the key when, and only when, the entries of the tree have the key,
    /// even when the keys are not sorted; the result is the same after the changes of the tree.
    /// </summary>
    [FuzzTarget("pdf-name-tree", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetNameTreeSeeds))]
    internal static void NameTree(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        var root = new PdfDictionary();
        var nodes = new List<PdfDictionary> { root };
        var leaves = new List<PdfArray>();
        var value = 0;
        while (!data.IsEmpty && nodes.Count < 64)
        {
            var parent = nodes[FuzzReader.ReadByte(ref data) % nodes.Count];
            var flags = FuzzReader.ReadByte(ref data);
            var keys = new List<byte>();
            for (var count = flags & 7; count > 0 && !data.IsEmpty; count--)
            {
                keys.Add(FuzzReader.ReadByte(ref data));
            }

            if ((flags & 8) != 0)
            {
                keys.Sort();
            }

            var names = new PdfArray();
            foreach (var key in keys)
            {
                names.Add(PdfString.FromBytes([key]));
                names.Add(PdfInteger.Get(value++));
            }

            var node = new PdfDictionary { [PdfNames.Names] = names };
            if (parent.Get<PdfArray>(PdfNames.Kids) is not { } kids)
            {
                parent[PdfNames.Kids] = kids = new PdfArray();
            }

            kids.Add(node);
            nodes.Add(node);
            leaves.Add(names);
        }

        Check();
        if (leaves.Count > 0)
        {
            leaves[^1].Add(PdfString.FromBytes([42]));
            leaves[^1].Add(PdfInteger.Get(value));
            Check();
        }

        PdfNameTree.SetEntries(root, PdfNameTree.GetEntries(root));
        FuzzAssert.True(PdfNameTree.IsSortedNode(root), "The entries written are not sorted");
        Check();

        void Check()
        {
            var entries = PdfNameTree.GetEntries(root).ToLookup(entry => entry.Key.Span[0], entry => ((PdfInteger)entry.Value).Value);
            for (var key = 0; key <= byte.MaxValue; key++)
            {
                var found = PdfNameTree.Find(document, root, [(byte)key]);
                FuzzAssert.Equal(entries.Contains((byte)key), found is not null, "A search does not agree with the entries of the tree");
                FuzzAssert.True(found is null || entries[(byte)key].Contains(((PdfInteger)found).Value), $"The value found for the key {key} is the value of another key");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameTreeSeeds()
    {
        yield return ("sorted", [0, 8 | 3, 1, 2, 3, 0, 8 | 3, 4, 5, 6]);
        yield return ("unsorted", [0, 4, 9, 3, 7, 1, 0, 2, 8, 2]);
        yield return ("nested", [0, 0, 1, 8 | 2, 10, 20, 1, 8 | 2, 30, 40, 0, 1, 42]);
        yield return ("duplicates", [0, 8 | 4, 5, 5, 5, 6, 0, 8 | 2, 5, 6]);
        yield return ("empty", []);
    }

    /// <summary>Checks that a file holds none of the texts, in its bytes and in the strings and the decoded streams of its objects, those nothing refers to included.</summary>
    private static void CheckHoldsNoSecret(byte[] file, List<string> secrets)
    {
        if (secrets.Count == 0)
            return;

        CheckData(file);
        var document = PdfDocument.Open(file, ReadOptions);
        var stack = new Stack<PdfObject>();
        foreach (var reference in document.Objects.GetReferences())
        {
            stack.Push(reference.Resolve());
            while (stack.TryPop(out var item))
            {
                switch (item)
                {
                    case PdfString text:
                        CheckText(text.ToText());
                        break;
                    case PdfArray array:
                        foreach (var element in array)
                        {
                            stack.Push(element);
                        }

                        break;
                    case PdfDictionary dictionary:
                        foreach (var entry in dictionary)
                        {
                            stack.Push(entry.Value);
                        }

                        break;
                    case PdfStream stream:
                        stack.Push(stream.Dictionary);
                        CheckData(stream.GetDecodedData());
                        break;
                }
            }
        }

        void CheckText(string text)
        {
            foreach (var secret in secrets)
            {
                FuzzAssert.False(text.Contains(secret, StringComparison.Ordinal), $"A string of the file holds '{secret}'");
            }
        }

        void CheckData(byte[] data)
        {
            foreach (var secret in secrets)
            {
                FuzzAssert.False(data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(secret)) >= 0, $"The bytes of the file hold '{secret}'");
            }
        }
    }
}
