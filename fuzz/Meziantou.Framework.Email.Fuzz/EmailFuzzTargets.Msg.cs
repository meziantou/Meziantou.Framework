using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Email.Internals.Cfb;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The .msg reader reads any input or throws an <see cref="EmailException"/>. Writing an item that was read and reading it
/// back is stable: the first copy can lose what an .msg file of the writer cannot express, the next ones change nothing.
/// A compound file the writer writes reads back with the same storages and streams.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string MsgSeedPrefix = "TestData/Msg/";

    private static readonly byte[][] MsgTokens =
    FuzzDictionary.Binary([
        BinaryToken([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]), BinaryToken([0x3E, 0x00, 0x03, 0x00, 0xFE, 0xFF, 0x09, 0x00, 0x06, 0x00]), BinaryToken([0x3E, 0x00, 0x04, 0x00, 0xFE, 0xFF, 0x0C, 0x00, 0x06, 0x00]),
        BinaryToken([0xFE, 0xFF, 0xFF, 0xFF]), BinaryToken([0xFD, 0xFF, 0xFF, 0xFF]), BinaryToken([0xFC, 0xFF, 0xFF, 0xFF]), BinaryToken([0x00, 0x10, 0x00, 0x00]),
        Utf16Token("Root Entry"), Utf16Token("__properties_version1.0"), Utf16Token("__nameid_version1.0"), Utf16Token("__recip_version1.0_#00000000"), Utf16Token("__attach_version1.0_#00000000"),
        Utf16Token("__substg1.0_0037001F"), Utf16Token("__substg1.0_1000001F"), Utf16Token("__substg1.0_3701000D"), Utf16Token("__substg1.0_37010102"), Utf16Token("__substg1.0_00030102"), Utf16Token("__substg1.0_8000101F-00000000"),
        BinaryToken([0x1F, 0x00, 0x37, 0x00, 0x06, 0x00, 0x00, 0x00]), BinaryToken([0x03, 0x00, 0x05, 0x37, 0x06, 0x00, 0x00, 0x00]), BinaryToken([0x0D, 0x00, 0x01, 0x37, 0x06, 0x00, 0x00, 0x00]),
    ]);

    [FuzzTarget("msg-read", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetMsgSeeds))]
    [FuzzDictionary(nameof(MsgTokens))]
    internal static void MsgRead(ReadOnlySpan<byte> data)
    {
        try
        {
            var item = MsgFile.Load(data.ToArray(), ReadOptions);
            DescribeItem(item, [], "", depth: 0);
            FuzzAssert.True(CountEmbeddedMessages(item) <= ReadOptions.MaxEmbeddedMessageCount, "The item has more embedded messages than the limit");
        }
        catch (EmailException)
        {
        }

        try
        {
            _ = MsgFile.IsTemplate(data.ToArray());
        }
        catch (EmailException)
        {
        }
    }

    [FuzzTarget("msg-roundtrip", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetMsgSeeds))]
    [FuzzDictionary(nameof(MsgTokens))]
    internal static void MsgRoundTrip(ReadOnlySpan<byte> data)
    {
        MapiMessage item;
        var first = new List<string>();
        try
        {
            item = MsgFile.Load(data.ToArray(), ReadOptions);
            item = MsgFile.Load(MsgFile.ToByteArray(MapiMessageBuilder.FromMessage(item)));

            // The values are copied as they are: a malformed value (a compressed RTF body...) is malformed in the copy too
            DescribeItem(item, first, "", depth: 0);
        }
        catch (EmailException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // A limit of the writer: more than 32,767 named properties, embedded messages nested too deeply...
            return;
        }

        // The copy of the copy is written as an Outlook template, which has the same content
        var template = MsgFile.ToByteArray(MapiMessageBuilder.FromMessage(item), template: true);
        FuzzAssert.True(MsgFile.IsTemplate(template), "The template is not a template");
        FuzzAssert.Equal(EmailFileFormat.OutlookTemplate, EmailFormatDetector.Detect(template), "The template is not detected as a template");
        var second = new List<string>();
        DescribeItem(MsgFile.Load(template), second, "", depth: 0);
        FuzzAssert.Equal(string.Join('\n', first), string.Join('\n', second), "The copy of the copy of an item differs from the copy");
    }

    /// <summary>Writes the storages and streams the input describes in a compound file, and reads them back.</summary>
    [FuzzTarget("cfb-write")]
    [FuzzSeedSource(nameof(GetCompoundFileWriteSeeds))]
    [FuzzDictionary(nameof(MsgTokens))]
    internal static void CompoundFileWrite(ReadOnlySpan<byte> data)
    {
        var root = new CfbWriterStorage("Root Entry");
        var storages = new List<CfbWriterStorage> { root };
        var count = FuzzReader.ReadByte(ref data);
        root.Clsid = new Guid(count, 1, 2, new byte[8]);
        for (var i = 0; i < count && !data.IsEmpty; i++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var parent = FuzzReader.Pick(storages, FuzzReader.ReadByte(ref data));

            // The names differ by their number, and the letters before it test the order of the tree
            var name = new StringBuilder();
            var letters = FuzzReader.ReadByte(ref data) % 12;
            for (var j = 0; j < letters; j++)
            {
                name.Append((char)FuzzReader.Pick("aBcDeFgHiJ_-.é"u8.ToArray().Select(b => (char)b).ToArray(), FuzzReader.ReadByte(ref data)));
            }

            name.Append('#').Append(i);
            if (kind % 4 == 0)
            {
                var storage = parent.AddStorage(name.ToString());
                storage.Clsid = new Guid(i, (short)kind, 3, new byte[8]);
                storages.Add(storage);
            }
            else
            {
                var size = (FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8)) % 10_000;
                var content = new byte[size];
                var seed = FuzzReader.ReadByte(ref data);
                for (var j = 0; j < content.Length; j++)
                {
                    content[j] = (byte)(seed + (j * 7));
                }

                parent.AddStream(name.ToString(), content);
            }
        }

        using var stream = new MemoryStream();
        CompoundFileWriter.Write(root, stream);
        CompareCompoundFile(root, CompoundFile.Read(stream.ToArray(), long.MaxValue).Root, "");
    }

    /// <summary>Returns the number of embedded messages of an item, all levels together.</summary>
    private static int CountEmbeddedMessages(MapiMessage item)
    {
        var result = 0;
        foreach (var attachment in item.Attachments)
        {
            if (attachment.GetEmbeddedMessage() is { } embedded)
            {
                result += 1 + CountEmbeddedMessages(embedded);
            }
        }

        return result;
    }

    private static void CompareCompoundFile(CfbWriterStorage expected, CfbEntry actual, string path)
    {
        FuzzAssert.Equal(expected.Clsid, actual.Clsid, "The storage '" + path + "' has a different class identifier");
        FuzzAssert.Equal(expected.Storages.Count + expected.Streams.Count, actual.Children.Count, "The storage '" + path + "' has a different number of entries");
        foreach (var (name, content) in expected.Streams)
        {
            var entry = actual.GetChild(name);
            FuzzAssert.True(entry is { IsStream: true }, "The stream '" + path + "/" + name + "' is missing");
            FuzzAssert.True(entry.ReadStream().AsSpan().SequenceEqual(content), "The stream '" + path + "/" + name + "' differs");
        }

        foreach (var storage in expected.Storages)
        {
            var entry = actual.GetChild(storage.Name);
            FuzzAssert.True(entry is { IsStorage: true }, "The storage '" + path + "/" + storage.Name + "' is missing");
            CompareCompoundFile(storage, entry, path + "/" + storage.Name);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMsgSeeds()
    {
        var assembly = typeof(EmailFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(MsgSeedPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[MsgSeedPrefix.Length..], memory.ToArray());
        }

        // A file of the writer, with an embedded message and a multi-valued named property
        var embedded = new MapiMessageBuilder { Subject = "Inner", Body = "Inner body" };
        embedded.Attachments.Add(MapiAttachmentBuilder.FromContent("a.txt", "abc"u8.ToArray()));
        var message = new MapiMessageBuilder { Subject = "Hello", Body = "Body", Categories = ["Red", "Blue"] };
        message.Recipients.Add(new MapiRecipientBuilder("Bob", "bob@example.com"));
        message.Attachments.Add(MapiAttachmentBuilder.FromMessage(embedded));
        yield return ("writer", MsgFile.ToByteArray(message));
        yield return ("shared-storages", MalformedFiles.MsgWithSharedStorages(levels: 7));
        yield return ("shared-content", MalformedFiles.MsgWithSharedContent(count: 3, size: 5000));
        yield return ("shared-small-content", MalformedFiles.MsgWithSharedContent(count: 3, size: 500));
        yield return ("shared-names", MalformedFiles.MsgWithSharedNames(count: 1000, nameLength: 4000, overlap: false));
        yield return ("overlapping-names", MalformedFiles.MsgWithSharedNames(count: 1000, nameLength: 4000, overlap: true));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompoundFileWriteSeeds()
    {
        yield return ("empty", [0]);
        yield return ("streams", [3, 1, 0, 2, 0, 1, 10, 0, 7, 2, 0, 3, 1, 2, 3, 0x10, 0x10, 9, 1, 0, 0, 0x00, 0x20, 4]);
        yield return ("storages", [4, 0, 0, 1, 2, 0, 0, 0, 3, 1, 1, 1, 0, 1, 3, 4, 2, 0, 10, 0, 0x50, 0, 1]);
    }

    private static string Utf16Token(string value) => BinaryToken(Encoding.Unicode.GetBytes(value));
}
