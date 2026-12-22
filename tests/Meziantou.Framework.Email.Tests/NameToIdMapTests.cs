using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Email.Internals;
using Meziantou.Framework.Email.Internals.Ltp;
using Meziantou.Framework.Email.Internals.Ndb;

namespace Meziantou.Framework.Email.Tests;

public sealed class NameToIdMapTests
{
    public static TheoryData<string> OutlookFiles => ["java-libpst-dist-list.pst", "libyal-outlook.pst", "outlook-pst-rs-Empty.pst", "tika-variousBodyTypes.pst", "java-libpst-example-2013.ost"];

    /// <summary>The hash buckets of the files Outlook wrote contain each entry of the entry stream, with the hash the writer computes.</summary>
    [Theory]
    [MemberData(nameof(OutlookFiles))]
    public void Buckets_MatchOutlook(string fileName)
    {
        using var file = PstFile.Open(PstOracleTests.GetPath(fileName));
        var node = file.Reader.GetNode(Nids.NameToIdMap)!;
        var pc = new PropertyContext(node);
        var source = new PstPropertySource(file.Context, pc.Heap, node);
        byte[] Get(ushort id) => pc.Properties.FirstOrDefault(p => p.Tag.Id == id) is { Tag.Type: MapiPropertyType.Binary } p ? source.ReadBytes(p) : [];

        var entries = Get(NameToIdMap.EntryStreamId);
        var strings = Get(NameToIdMap.StringStreamId);
        var bucketCount = pc.Properties.First(p => p.Tag.Id == NameToIdMap.BucketCountId).Inline!;
        var count = BinaryPrimitives.ReadInt32LittleEndian(bucketCount);
        var buckets = new Dictionary<int, HashSet<ulong>>();
        for (var i = 0; i < count; i++)
        {
            var bucket = Get((ushort)(0x1000 + i));
            var set = new HashSet<ulong>();
            for (var offset = 0; offset + 8 <= bucket.Length; offset += 8)
            {
                set.Add(BinaryPrimitives.ReadUInt64LittleEndian(bucket.AsSpan(offset)));
            }

            buckets[i] = set;
        }

        Assert.Equal(251, count);
        for (var offset = 0; offset + 8 <= entries.Length; offset += 8)
        {
            var record = NameToIdMapWriter.CreateBucketRecord(entries.AsSpan(offset, 8), strings);
            var bucket = NameToIdMapWriter.GetBucket(record, count);
            Assert.Contains(BinaryPrimitives.ReadUInt64LittleEndian(record), buckets[bucket]);
        }
    }

    [Fact]
    public void FromStreams_EntriesWithTheSameName()
    {
        var name = PropertyValueCodec.EncodeUnicode("x-name");
        var map = NameToIdMap.FromStreams([], CreateEntries([0, 0, 0]), [.. BitConverter.GetBytes(name.Length), .. name]);
        for (ushort id = 0x8000; id < 0x8003; id++)
        {
            Assert.Equal("x-name", map.GetName(id)?.Name);
        }

        Assert.Same(map.GetName(0x8000)!.Name, map.GetName(0x8002)!.Name);
    }

    [Fact]
    public void FromStreams_OverlappingNames()
    {
        // Each name is the rest of the stream, up to its end: together, the names are never larger than the stream
        var strings = new byte[4096];
        var offsets = new List<int>();
        for (var offset = 0; offset < strings.Length - 4; offset += 4)
        {
            BinaryPrimitives.WriteInt32LittleEndian(strings.AsSpan(offset), strings.Length - offset - 4);
            offsets.Add(offset);
        }

        var map = NameToIdMap.FromStreams([], CreateEntries([.. offsets]), strings);
        var size = Enumerable.Range(0, offsets.Count).Sum(i => (map.GetName((ushort)(0x8000 + i))?.Name?.Length ?? 0) * 2);
        Assert.InRange(size, 1, strings.Length);
    }

    [Fact]
    public void LongName()
    {
        var name = PropertyValueCodec.EncodeUnicode(new string('a', 5000));
        var map = NameToIdMap.FromStreams([], CreateEntries([0]), [.. BitConverter.GetBytes(name.Length), .. name]);
        Assert.Null(map.GetName(0x8000));

        var message = new MapiMessageBuilder { Subject = "a" };
        message.Properties.Set(new MapiNamedProperty(MapiPropertySets.PublicStrings, new string('a', 4096)), MapiPropertyType.Integer32, 1);
        Assert.Equal(1, MsgFile.Load(MsgFile.ToByteArray(message)).Properties.GetValueOrDefault<int>(new MapiNamedProperty(MapiPropertySets.PublicStrings, new string('a', 4096))));
        Assert.Equal(1, TnefFile.Load(TnefFile.ToByteArray(message)).Properties.GetValueOrDefault<int>(new MapiNamedProperty(MapiPropertySets.PublicStrings, new string('a', 4096))));
        message.Properties.Set(new MapiNamedProperty(MapiPropertySets.PublicStrings, new string('a', 4097)), MapiPropertyType.Integer32, 1);
        Assert.Throws<ArgumentException>(() => MsgFile.ToByteArray(message));
    }

    /// <summary>Creates the entries of string names of PS_PUBLIC_STRINGS, at the given offsets of the string stream.</summary>
    private static byte[] CreateEntries(int[] offsets)
    {
        var result = new byte[offsets.Length * 8];
        for (var i = 0; i < offsets.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(i * 8), offsets[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan((i * 8) + 4), (2 << 1) | 1);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan((i * 8) + 6), (ushort)i);
        }

        return result;
    }
}
