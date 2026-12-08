#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Bencode.Torrent;

namespace Meziantou.Framework.Bencode.Benchmarks;

[MemoryDiagnoser]
public class DecodeBenchmarks
{
    private byte[] _data = [];

    /// <summary>The number of files of the multi-file torrent. Each file adds a dictionary and a path list.</summary>
    [Params(10, 1000)]
    public int FileCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = CreateTorrent(FileCount);
    }

    [Benchmark]
    public BencodeDocument Parse() => BencodeDocument.Parse(_data);

    [Benchmark]
    public TorrentFile ParseTorrent() => TorrentFile.Parse(_data);

    [Benchmark]
    public async Task<BencodeValue> ReadValueAsync()
    {
        await using var reader = new BencodeReader(new MemoryStream(_data, writable: false));
        await reader.ReadAsync();
        return await reader.ReadValueAsync();
    }

    [Benchmark]
    public ValueTask<TorrentFile> ParseTorrentAsync() => TorrentFile.ParseAsync(new MemoryStream(_data, writable: false));

    /// <summary>Builds a multi-file torrent: a root dictionary with the usual keys, and an info dictionary with a file list and a pieces string.</summary>
    private static byte[] CreateTorrent(int fileCount)
    {
        const int PieceLength = 256 * 1024;
        var random = new Random(42);
        var files = new BencodeList();
        long totalLength = 0;
        for (var i = 0; i < fileCount; i++)
        {
            var length = random.NextInt64(1024, 16L * 1024 * 1024);
            totalLength += length;
            files.Add(new BencodeDictionary
            {
                { Key("length"), new BencodeInteger(length) },
                { Key("md5sum"), Text(Convert.ToHexStringLower(random.GetItems<byte>(Enumerable.Range(0, 256).Select(value => (byte)value).ToArray(), 16))) },
                { Key("path"), new BencodeList([Text("directory-" + (i % 10).ToString(CultureInfo.InvariantCulture)), Text("file-" + i.ToString(CultureInfo.InvariantCulture) + ".bin")]) },
            });
        }

        var pieceCount = (int)((totalLength + PieceLength - 1) / PieceLength);
        var pieces = new byte[pieceCount * 20];
        random.NextBytes(pieces);

        var info = new BencodeDictionary
        {
            { Key("files"), files },
            { Key("name"), Text("benchmark-torrent") },
            { Key("piece length"), new BencodeInteger(PieceLength) },
            { Key("pieces"), new BencodeString(pieces) },
            { Key("private"), new BencodeInteger(1) },
            { Key("source"), Text("benchmark") },
        };

        var root = new BencodeDictionary
        {
            { Key("announce"), Text("http://tracker.example.com:6969/announce") },
            { Key("announce-list"), new BencodeList([new BencodeList([Text("http://tracker.example.com:6969/announce")]), new BencodeList([Text("udp://tracker.example.org:1337/announce"), Text("udp://tracker.example.net:80/announce")])]) },
            { Key("comment"), Text("A torrent used by the benchmarks") },
            { Key("created by"), Text("Meziantou.Framework.Bencode.Benchmarks") },
            { Key("creation date"), new BencodeInteger(1_700_000_000) },
            { Key("encoding"), Text("UTF-8") },
            { Key("info"), info },
            { Key("url-list"), new BencodeList([Text("https://mirror.example.com/files/"), Text("https://mirror.example.org/files/")]) },
        };

        return new BencodeDocument(root).ToArray();
    }

    private static BencodeString Key(string value) => Text(value);

    private static BencodeString Text(string value) => new(Encoding.UTF8.GetBytes(value));
}
