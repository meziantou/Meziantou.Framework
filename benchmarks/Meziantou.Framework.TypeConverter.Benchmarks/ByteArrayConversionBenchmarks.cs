using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.TypeConverter.Benchmarks;

[MemoryDiagnoser]
public class ByteArrayConversionBenchmarks
{
    private static readonly object Hex = "0A1B2C";
    private static readonly object PrefixedHex = "0x0A1B2C3D";
    private static readonly object Base64 = "AQIDBA==";
    private static readonly object Invalid = "not base64";

    [Benchmark]
    public byte[]? HexText() => ConvertUtilities.ChangeType<byte[]?>(Hex, defaultValue: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public byte[]? PrefixedHexText() => ConvertUtilities.ChangeType<byte[]?>(PrefixedHex, defaultValue: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public byte[]? Base64Text() => ConvertUtilities.ChangeType<byte[]?>(Base64, defaultValue: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public byte[]? InvalidText() => ConvertUtilities.ChangeType<byte[]?>(Invalid, defaultValue: null, CultureInfo.InvariantCulture);
}
