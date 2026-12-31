namespace Meziantou.Framework.Tests;

public sealed class ByteSizeTests
{
    [Fact]
    public void ReadmeExample_Usage()
    {
#pragma warning disable MA0011 // The readme also shows the TryParse overload that uses the current culture
        #region ByteSize_Usage
        // Create an instance of ByteSize
        var size = new ByteSize(10); // 10 bytes
        Assert.Equal(new ByteSize(10_000), ByteSize.FromKiloBytes(10));
        Assert.Equal(new ByteSize(10_000_000_000), ByteSize.From(10, ByteSizeUnit.GigaByte));
        Assert.Equal(ByteSize.FromMegaBytes(10), ByteSize.Parse("10MB", CultureInfo.InvariantCulture));
        Assert.True(ByteSize.TryParse("10MB", out var parsedSize)); // Uses the current culture
        Assert.True(ByteSize.TryParse("10MB", CultureInfo.InvariantCulture, out var parsedSizeInvariant));
        Assert.Equal(ByteSize.FromMegaBytes(10), parsedSizeInvariant);

        // Formatting
        Assert.Equal("10B", size.ToString(CultureInfo.InvariantCulture)); // Automatically find the best unit
        Assert.Equal("1.5MB", ByteSize.FromKiloBytes(1500).ToString("MB", CultureInfo.InvariantCulture)); // Display the value in megabytes
        // Supports B, kB, kiB, MB, MiB, GB, GiB, TB, TiB, PB, PiB, EB, EiB

        // Comparisons
        var a = ByteSize.FromKiloBytes(1);
        var b = ByteSize.FromMegaBytes(1);
        Assert.False(a == b);
        Assert.True(a != b);
        Assert.True(a < b);
        Assert.True(a <= b);
        Assert.False(a > b);
        Assert.False(a >= b);
        #endregion
#pragma warning restore MA0011

        Assert.Equal(ByteSize.FromMegaBytes(10), parsedSize);
    }

    [Fact]
    public void Documentation_Example()
    {
        #region ByteSize_Example
        // Create an instance
        var size = new ByteSize(1024);
        var size2 = ByteSize.FromKiloBytes(10);
        var size3 = ByteSize.Parse("10MB", CultureInfo.InvariantCulture);
        Assert.Equal(10_000, size2.Value);
        Assert.Equal(10_000_000, size3.Value);

        // Format with automatic unit selection
        Assert.Equal("1.024kB", size.ToString(CultureInfo.InvariantCulture)); // decimal units
        Assert.Equal("1kiB", size.ToString("gi", CultureInfo.InvariantCulture)); // binary units

        // Format with specific unit
        Assert.Equal("0.001024MB", size.ToString("MB", CultureInfo.InvariantCulture));

        // Perform arithmetic operations
        var total = ByteSize.FromKiloBytes(1) + ByteSize.FromKiloBytes(2);
        Assert.Equal("3kB", total.ToString(CultureInfo.InvariantCulture));
        #endregion
    }

    [Fact]
    public void Documentation_Create()
    {
        #region ByteSize_Create
        var a = new ByteSize(1_500);                       // 1,500 bytes
        var b = ByteSize.FromKiloBytes(1.5);               // 1.5 × 1,000 bytes
        var c = ByteSize.FromKibiBytes(1);                 // 1 × 1,024 bytes
        var d = ByteSize.From(2, ByteSizeUnit.MebiByte);   // 2 × 1,048,576 bytes
        ByteSize e = 4_096;                                // implicit conversion from long

        Assert.Equal(a, b);
        Assert.Equal(1_024, c.Value);
        Assert.Equal(2_097_152, d.Value);
        Assert.Equal(4_096, e.Value);

        // Read the value in another unit
        Assert.Equal(1.5, a.GetValue(ByteSizeUnit.KiloByte));
        Assert.Equal(2, d.GetValue(ByteSizeUnit.MebiByte));
        #endregion
    }

    [Fact]
    public void Documentation_Format()
    {
        #region ByteSize_Format
        var size = new ByteSize(1_536_000);

        // Best decimal unit (kB, MB, GB, ...)
        Assert.Equal("1.536MB", size.ToString(CultureInfo.InvariantCulture));
        Assert.Equal("1.54MB", size.ToString("G2", CultureInfo.InvariantCulture));

        // Best binary unit (kiB, MiB, GiB, ...)
        Assert.Equal("1.46484375MiB", size.ToString("Gi", CultureInfo.InvariantCulture));
        Assert.Equal("1.46MiB", size.ToString("Gi2", CultureInfo.InvariantCulture));

        // A given unit, with or without a number of decimals
        Assert.Equal("1536kB", size.ToString("kB", CultureInfo.InvariantCulture));
        Assert.Equal("1500.000kiB", size.ToString("kiB3", CultureInfo.InvariantCulture));
        Assert.Equal("1536kB", size.ToString(ByteSizeUnit.KiloByte, CultureInfo.InvariantCulture));

        // Format strings work in interpolated strings and string.Format
        Assert.Equal("Downloaded 1.46MiB", string.Create(CultureInfo.InvariantCulture, $"Downloaded {size:Gi2}"));
        #endregion
    }

    [Fact]
    public void Documentation_Parse()
    {
        #region ByteSize_Parse
        Assert.Equal(1_500, ByteSize.Parse("1.5kB", CultureInfo.InvariantCulture).Value);
        Assert.Equal(1_536, ByteSize.Parse("1.5 kiB", CultureInfo.InvariantCulture).Value);
        Assert.Equal(42, ByteSize.Parse("42", CultureInfo.InvariantCulture).Value); // No unit: bytes

        // Units are case-insensitive: "KB" is a kilobyte (1,000 bytes), "KIB" a kibibyte (1,024 bytes)
        Assert.Equal(1_000, ByteSize.Parse("1KB", CultureInfo.InvariantCulture).Value);
        Assert.Equal(1_024, ByteSize.Parse("1KIB", CultureInfo.InvariantCulture).Value);

        // UTF-8 text
        Assert.Equal(1_500, ByteSize.Parse("1.5kB"u8).Value);

        // Invalid text, and sizes that do not fit in a long, are rejected
        Assert.False(ByteSize.TryParse("ten MB", CultureInfo.InvariantCulture, out _));
        Assert.False(ByteSize.TryParse("100EB", CultureInfo.InvariantCulture, out _));
        #endregion
    }

    [Fact]
    public void Documentation_Arithmetic()
    {
        #region ByteSize_Arithmetic
        var total = ByteSize.FromMegaBytes(1) + ByteSize.FromKiloBytes(500);
        Assert.Equal("1.5MB", total.ToString(CultureInfo.InvariantCulture));

        var remaining = ByteSize.FromGigaBytes(1) - total;
        Assert.Equal(998_500_000, remaining.Value);

        Assert.Equal(ByteSize.FromMegaBytes(3), total * 2);
        Assert.Equal(ByteSize.FromKiloBytes(750), total / 2);

        var files = new[] { ByteSize.FromKiloBytes(3), ByteSize.FromMegaBytes(1), new ByteSize(10) };
        Assert.Equal(ByteSize.FromMegaBytes(1), files.Max());
        Assert.True(files[0] < files[1]);

        // Additions and multiplications are checked
        Assert.Throws<OverflowException>(() => _ = ByteSize.MaxValue + ByteSize.FromBytes(1));
        #endregion
    }

    [Theory]
    [InlineData(10L, null, "10B")]
    [InlineData(10L, "", "10B")]
    [InlineData(10L, "B", "10B")]
    [InlineData(1_000L, "kB", "1kB")]
    [InlineData(1_500L, "kB", "1.5kB")]
    [InlineData(1_500L, "kB2", "1.50kB")]
    [InlineData(1_024L, "kiB", "1kiB")]
    [InlineData(1_024L, "fi", "1kiB")]
    [InlineData(1_000_000L, "MB", "1MB")]
    [InlineData(1_000_000L, "", "1MB")]
    [InlineData(1_000_000L, "f", "1MB")]
    [InlineData(1_510_000L, "f1", "1.5MB")]
    [InlineData(1_510_000L, "", "1.51MB")]
    [InlineData(1_510_000L, "f2", "1.51MB")]
    [InlineData(1_000_000_000_000_000L, "PB", "1PB")]
    [InlineData(1_000_000_000_000_000_000L, "EB", "1EB")]
    [InlineData(1_000_000_000_000_000_000L, "", "1EB")]
    [InlineData(1_152_921_504_606_846_976L, "EiB", "1EiB")]
    [InlineData(1_152_921_504_606_846_976L, "gi", "1EiB")]
    public void ToString_Test(long length, string? format, string expectedValue)
    {
        var byteSize = new ByteSize(length);
        var formattedValue = byteSize.ToString(format, CultureInfo.InvariantCulture);
        Assert.Equal(expectedValue, formattedValue);
        Assert.Equal(ByteSize.Parse(expectedValue, CultureInfo.InvariantCulture), ByteSize.Parse(formattedValue, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(10L, ByteSizeUnit.Byte, "10B")]
    [InlineData(1_000L, ByteSizeUnit.KiloByte, "1kB")]
    [InlineData(1_500L, ByteSizeUnit.KiloByte, "1.5kB")]
    [InlineData(1_024L, ByteSizeUnit.KibiByte, "1kiB")]
    [InlineData(1_000_000L, ByteSizeUnit.MegaByte, "1MB")]
    public void ToString_Unit_Test(long length, ByteSizeUnit unit, string expectedValue)
    {
        var byteSize = new ByteSize(length);
        var formattedValue = byteSize.ToString(unit, CultureInfo.InvariantCulture);
        Assert.Equal(expectedValue, formattedValue);
    }

    [Theory]
    [InlineData(-10L, "", "-10B")]
    [InlineData(-1_500L, "", "-1.5kB")]
    [InlineData(-1_500_000_000L, "", "-1.5GB")]
    [InlineData(-1_024L, "gi", "-1kiB")]
    [InlineData(-1_073_741_824L, "gi", "-1GiB")]
    [InlineData(long.MinValue, "gi", "-8EiB")]
    public void ToString_NegativeValue_UsesScaledUnit(long length, string format, string expectedValue)
    {
        Assert.Equal(expectedValue, new ByteSize(length).ToString(format, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(1_500L, "", "1.5kB")]
    [InlineData(1_500_000_000L, "", "1.5GB")]
    [InlineData(1_073_741_824L, "gi", "1GiB")]
    public void ToString_NegativeValue_MatchesPositiveApartFromTheSign(long length, string format, string expectedValue)
    {
        Assert.Equal(expectedValue, new ByteSize(length).ToString(format, CultureInfo.InvariantCulture));
        Assert.Equal("-" + expectedValue, new ByteSize(-length).ToString(format, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("1", 1L)]
    [InlineData("1b", 1L)]
    [InlineData("1B", 1L)]
    [InlineData("1 B", 1L)]
    [InlineData("1 KB", 1000L)]
    [InlineData("1 kiB", 1024L)]
    [InlineData("1.5 kB", 1500L)]
    [InlineData("1PB", 1_000_000_000_000_000L)]
    [InlineData("1EB", 1_000_000_000_000_000_000L)]
    [InlineData("1eb", 1_000_000_000_000_000_000L)]
    [InlineData("1 EiB", 1_152_921_504_606_846_976L)]
    [InlineData("1PiB", 1_125_899_906_842_624L)]
    public void Parse(string str, long expectedValue)
    {
        var actual = ByteSize.Parse(str, CultureInfo.InvariantCulture);
        var parsed = ByteSize.TryParse(str, CultureInfo.InvariantCulture, out var actualTry);

        Assert.Equal(expectedValue, actual.Value);
        Assert.Equal(expectedValue, actualTry.Value);
        Assert.True(parsed);
    }

    [Theory]
    [InlineData("1Bk")]
    [InlineData("1AB")]
    public void Parse_Invalid(string str)
    {
        Assert.Throws<FormatException>(() => ByteSize.Parse(str, CultureInfo.InvariantCulture));

        var parsed = ByteSize.TryParse(str, CultureInfo.InvariantCulture, out var actualTry);
        Assert.False(parsed);
    }

    [Theory]
    [InlineData("ZZZ")]
    [InlineData("Q")]
    [InlineData("2")]
    public void ToString_InvalidFormat_ThrowsFormatException(string format)
    {
        Assert.Throws<FormatException>(() => new ByteSize(10).ToString(format, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void StringFormat_InvalidFormat_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => string.Format(CultureInfo.InvariantCulture, "{0:ZZZ}", new ByteSize(10)));
    }

    [Theory]
    [InlineData("KO")]
    [InlineData("ZZZ")]
    [InlineData("2")]
    [InlineData("MB2147483648")]
    [InlineData("MB1000000000")] // More than the maximum precision of a number
    [InlineData("B1000000000")]
    public void TryFormat_InvalidFormat_ThrowsFormatException(string format)
    {
        var size = new ByteSize(1_500);
        foreach (var length in new[] { 0, 1, 100 })
        {
            Assert.Throws<FormatException>(() => size.TryFormat(new char[length], out _, format, CultureInfo.InvariantCulture));
            Assert.Throws<FormatException>(() => size.TryFormat(new byte[length], out _, format, CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void InterpolatedString_InvalidFormat_ThrowsFormatException()
    {
        var size = new ByteSize(1_500);
        Assert.Throws<FormatException>(() => string.Create(CultureInfo.InvariantCulture, $"{size:KO}"));
        Assert.Throws<FormatException>(() => new System.Text.StringBuilder().Append(CultureInfo.InvariantCulture, $"{size:KO}"));
        Assert.Throws<FormatException>(() => System.Text.Unicode.Utf8.TryWrite(new byte[100], CultureInfo.InvariantCulture, $"{size:KO}", out _));
    }

    [Theory]
    [InlineData(1_500L, "G", "F")]
    [InlineData(1_500L, "G2", "F2")]
    [InlineData(1_024L, "Gi", "Fi")]
    [InlineData(1_024L, "Gi2", "Fi2")]
    public void ToString_FSpecifier_IsASynonymOfG(long value, string gFormat, string fFormat)
    {
        var size = new ByteSize(value);
        Assert.Equal(size.ToString(gFormat, CultureInfo.InvariantCulture), size.ToString(fFormat, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Operator_Add()
    {
        var result = ByteSize.FromKiloBytes(1) + ByteSize.FromKiloBytes(2);
        Assert.Equal(3000L, result);
    }

    [Fact]
    public void CompareTo_Object_Null_ReturnsGreaterThan()
    {
        Assert.Equal(1, ((IComparable)new ByteSize(1)).CompareTo(obj: null));
    }

    [Fact]
    public void CompareTo_Object_ByteSize_ComparesValues()
    {
        Assert.True(((IComparable)new ByteSize(1)).CompareTo(new ByteSize(2)) < 0);
        Assert.True(((IComparable)new ByteSize(2)).CompareTo(new ByteSize(1)) > 0);
        Assert.Equal(0, ((IComparable)new ByteSize(1)).CompareTo(new ByteSize(1)));
    }

    [Fact]
    public void CompareTo_Object_OtherType_ThrowsArgumentException()
    {
        var exception = Assert.Throws<ArgumentException>(() => ((IComparable)new ByteSize(1)).CompareTo("not a byte size"));
        Assert.Equal("obj", exception.ParamName);
    }

    [Fact]
    public void Subtract_SubtractsTheValue()
    {
        Assert.Equal(1_000L, ByteSize.FromKiloBytes(3).Subtract(ByteSize.FromKiloBytes(2)).Value);
    }

    [Fact]
    public void From_Overflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() => ByteSize.From(long.MaxValue, ByteSizeUnit.KiloByte));
        Assert.Throws<OverflowException>(() => ByteSize.FromGigaBytes(10_000_000_000L));
        Assert.Throws<OverflowException>(() => ByteSize.FromExaBytes(10));
        Assert.Throws<OverflowException>(() => ByteSize.From(1e30, ByteSizeUnit.MegaByte));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(double.NaN));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(double.PositiveInfinity));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(float.NaN));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(float.NegativeInfinity));
        Assert.Throws<OverflowException>(() => ByteSize.FromKibiBytes(double.NaN));
        Assert.Throws<OverflowException>(() => ByteSize.FromExaBytes(9.3));
        Assert.Throws<OverflowException>(() => ByteSize.FromExaBytes(-9.3f));
        Assert.Throws<OverflowException>(() => ByteSize.FromBytes((ulong)long.MaxValue + 1));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes((ulong)long.MaxValue));
        Assert.Throws<OverflowException>(() => ByteSize.FromExaBytes(10ul));
        Assert.Throws<OverflowException>(() => ByteSize.FromBytes(9_223_372_036_854_775_808m));
        Assert.Throws<OverflowException>(() => ByteSize.FromBytes(-9_223_372_036_854_775_809m));
        Assert.Throws<OverflowException>(() => ByteSize.FromExaBytes(9.223372036854775808m));
        Assert.Throws<OverflowException>(() => ByteSize.FromExbiBytes(8m));
        Assert.Throws<OverflowException>(() => ByteSize.FromExbiBytes(-8.0000000000000000009m));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(decimal.MaxValue));
        Assert.Throws<OverflowException>(() => ByteSize.FromKiloBytes(decimal.MinValue));
    }

    public static TheoryData<decimal, ByteSizeUnit, long> From_Decimal_Data { get; } = new()
    {
        { 2.01m, ByteSizeUnit.MegaByte, 2_010_000L },
        { -2.01m, ByteSizeUnit.MegaByte, -2_010_000L },
        { 1.0019m, ByteSizeUnit.KiloByte, 1_001L },
        { -1.0019m, ByteSizeUnit.KiloByte, -1_001L },
        { 1.9m, ByteSizeUnit.Byte, 1L },
        { -0.9m, ByteSizeUnit.Byte, 0L },
        { 0m, ByteSizeUnit.ExaByte, 0L },
        { 0.0000000000000000000000000001m, ByteSizeUnit.ExbiByte, 0L },
        { 1.5m, ByteSizeUnit.KibiByte, 1_536L },
        { 1.0000000000000000000000000000m, ByteSizeUnit.ExaByte, 1_000_000_000_000_000_000L },
        { 9.223372036854775807m, ByteSizeUnit.ExaByte, long.MaxValue },
        { -9.223372036854775808m, ByteSizeUnit.ExaByte, long.MinValue },
        { 9_223_372_036_854_775_807.9m, ByteSizeUnit.Byte, long.MaxValue },
        { -9_223_372_036_854_775_808.9m, ByteSizeUnit.Byte, long.MinValue },
        { -8m, ByteSizeUnit.ExbiByte, long.MinValue },
        { 7.999999999999999999999999999m, ByteSizeUnit.ExbiByte, long.MaxValue },

        // The product has more digits than a decimal can hold, and is rounded to the next whole number
        { 6.9999999999999999999999999999m, ByteSizeUnit.ExbiByte, (7L << 60) - 1 },
        { -6.9999999999999999999999999999m, ByteSizeUnit.ExbiByte, -(7L << 60) + 1 },
        { 0.0039062500000407859510054287m, ByteSizeUnit.ExbiByte, 4_503_599_627_417_518L }, // A double rounds it too
    };

    [Theory]
    [MemberData(nameof(From_Decimal_Data))]
    public void From_Decimal(decimal value, ByteSizeUnit unit, long expected)
    {
        Assert.Equal(expected, ByteSize.From(value, unit).Value);
    }

    [Fact]
    public void FromUnits_Decimal()
    {
        Assert.Equal(1L, ByteSize.FromBytes(1.9m).Value);
        Assert.Equal(2_010L, ByteSize.FromKiloBytes(2.01m).Value);
        Assert.Equal(2_010_000L, ByteSize.FromMegaBytes(2.01m).Value);
        Assert.Equal(2_010_000_000L, ByteSize.FromGigaBytes(2.01m).Value);
        Assert.Equal(2_010_000_000_000L, ByteSize.FromTeraBytes(2.01m).Value);
        Assert.Equal(2_010_000_000_000_000L, ByteSize.FromPetaBytes(2.01m).Value);
        Assert.Equal(2_010_000_000_000_000_000L, ByteSize.FromExaBytes(2.01m).Value);
        Assert.Equal(3L << 9, ByteSize.FromKibiBytes(1.5m).Value);
        Assert.Equal(3L << 19, ByteSize.FromMebiBytes(1.5m).Value);
        Assert.Equal(3L << 29, ByteSize.FromGibiBytes(1.5m).Value);
        Assert.Equal(3L << 39, ByteSize.FromTebiBytes(1.5m).Value);
        Assert.Equal(3L << 49, ByteSize.FromPebiBytes(1.5m).Value);
        Assert.Equal(3L << 59, ByteSize.FromExbiBytes(1.5m).Value);
    }

    [Fact]
    public void From_UInt64()
    {
        // A float cannot hold these values
        Assert.Equal(16_777_217L, ByteSize.FromBytes(16_777_217ul).Value);
        Assert.Equal(16_777_217_000L, ByteSize.From(16_777_217ul, ByteSizeUnit.KiloByte).Value);
        Assert.Equal(16_777_217L << 20, ByteSize.FromMebiBytes(16_777_217ul).Value);
        Assert.Equal(long.MaxValue, ByteSize.FromBytes((ulong)long.MaxValue).Value);
        Assert.Equal(9_000_000_000_000_000_000L, ByteSize.FromExaBytes(9ul).Value);
    }

    [Fact]
    public void From_AtTheEdgeOfLong_DoesNotThrow()
    {
        Assert.Equal(long.MaxValue, ByteSize.From(long.MaxValue, ByteSizeUnit.Byte).Value);
        Assert.Equal(9_223_000_000_000_000_000L, ByteSize.FromPetaBytes(9_223L).Value);
    }

    [Theory]
    [InlineData(1.001, ByteSizeUnit.KiloByte, 1_001L)]
    [InlineData(2.01, ByteSizeUnit.MegaByte, 2_010_000L)]
    [InlineData(-2.01, ByteSizeUnit.MegaByte, -2_010_000L)]
    [InlineData(2.01, ByteSizeUnit.GigaByte, 2_010_000_000L)]
    [InlineData(2.0099999999999993, ByteSizeUnit.MegaByte, 2_009_999L)] // The double before 2.01
    [InlineData(1.0019, ByteSizeUnit.KiloByte, 1_001L)]
    [InlineData(-1.0019, ByteSizeUnit.KiloByte, -1_001L)]
    [InlineData(0.0009, ByteSizeUnit.KiloByte, 0L)]
    [InlineData(-0.0, ByteSizeUnit.KiloByte, 0L)]
    [InlineData(double.Epsilon, ByteSizeUnit.ExaByte, 0L)]
    [InlineData(-2.2250738585072014E-308, ByteSizeUnit.ExaByte, 0L)]
    [InlineData(9.007199254740993, ByteSizeUnit.PetaByte, 9_007_199_254_740_993L)] // More than 2^53: a double cannot hold it
    [InlineData(9.1, ByteSizeUnit.ExaByte, 9_100_000_000_000_000_000L)]
    [InlineData(9_007_199_254_740_994, ByteSizeUnit.KiloByte, 9_007_199_254_740_994_000L)]
    [InlineData(1.9, ByteSizeUnit.Byte, 1L)]
    [InlineData(1_152_921_504_606_846_976, ByteSizeUnit.Byte, 1_152_921_504_606_846_976L)]
    [InlineData(1.5, ByteSizeUnit.KibiByte, 1_536L)]
    [InlineData(2.01, ByteSizeUnit.MebiByte, 2_107_637L)]
    public void From_Double(double value, ByteSizeUnit unit, long expected)
    {
        Assert.Equal(expected, ByteSize.From(value, unit).Value);
    }

    [Theory]
    [InlineData(2.01f, ByteSizeUnit.MegaByte, 2_010_000L)]
    [InlineData(2.01f, ByteSizeUnit.GigaByte, 2_010_000_000L)]
    [InlineData(-2.01f, ByteSizeUnit.TeraByte, -2_010_000_000_000L)]
    [InlineData(3f, ByteSizeUnit.TeraByte, 3_000_000_000_000L)]
    [InlineData(134_217_728f, ByteSizeUnit.KiloByte, 134_217_728_000L)] // The shortest text is 1.3421773E+08
    [InlineData(-134_217_728f, ByteSizeUnit.KiloByte, -134_217_728_000L)]
    [InlineData(1.0019f, ByteSizeUnit.KiloByte, 1_001L)]
    [InlineData(1.9f, ByteSizeUnit.Byte, 1L)]
    [InlineData(1.5f, ByteSizeUnit.KibiByte, 1_536L)]
    public void From_Single(float value, ByteSizeUnit unit, long expected)
    {
        Assert.Equal(expected, ByteSize.From(value, unit).Value);
    }

    [Fact]
    public void FromUnits_FloatingPoint_IsTheSameAsFrom()
    {
        Assert.Equal(1L, ByteSize.FromBytes(1.9).Value);
        Assert.Equal(1L, ByteSize.FromBytes(1.9f).Value);
        Assert.Equal(1_001L, ByteSize.FromKiloBytes(1.001).Value);
        Assert.Equal(2_010_000L, ByteSize.FromMegaBytes(2.01).Value);
        Assert.Equal(2_010_000L, ByteSize.FromMegaBytes(2.01f).Value);
        Assert.Equal(2_010_000_000L, ByteSize.FromGigaBytes(2.01).Value);
        Assert.Equal(2_010_000_000_000L, ByteSize.FromTeraBytes(2.01).Value);
        Assert.Equal(2_010_000_000_000_000L, ByteSize.FromPetaBytes(2.01).Value);
        Assert.Equal(2_010_000_000_000_000_000L, ByteSize.FromExaBytes(2.01).Value);
        Assert.Equal(1_536L, ByteSize.FromKibiBytes(1.5).Value);
        Assert.Equal(1_536L, ByteSize.FromKibiBytes(1.5f).Value);
    }

    [Fact]
    public void From_FloatingPoint_IsTheSameAsParsingTheShortestText()
    {
        (ByteSizeUnit Unit, string Name)[] units =
        [
            (ByteSizeUnit.KiloByte, "kB"), (ByteSizeUnit.MegaByte, "MB"), (ByteSizeUnit.GigaByte, "GB"),
            (ByteSizeUnit.TeraByte, "TB"), (ByteSizeUnit.PetaByte, "PB"), (ByteSizeUnit.ExaByte, "EB"),
        ];

#pragma warning disable CA5394 // The values do not need to be secure
        var random = new Random(42);
        foreach (var (unit, name) in units)
        {
            for (var i = 0; i < 20_000; i++)
            {
                // Numbers of bytes, with the doubles before and after them, of any magnitude
                var value = (double)(random.NextInt64() >> random.Next(63)) / (long)unit;
                Check(i / 1000d);
                Check(value);
                Check(Math.BitIncrement(value));
                Check(-Math.BitDecrement(value));
            }

            void Check(double value)
            {
                var text = value.ToString(CultureInfo.InvariantCulture) + name;
                if (ByteSize.TryParse(text, CultureInfo.InvariantCulture, out var expected))
                {
                    Assert.Equal(expected, ByteSize.From(value, unit));
                }
                else
                {
                    Assert.Throws<OverflowException>(() => ByteSize.From(value, unit));
                }

                // The text of a large whole float can be another number, and "F0" writes all its digits
                var single = (float)value;
                var singleText = single.ToString(float.IsInteger(single) ? "F0" : "R", CultureInfo.InvariantCulture);
                if (ByteSize.TryParse(singleText + name, CultureInfo.InvariantCulture, out expected))
                {
                    Assert.Equal(expected, ByteSize.From(single, unit));
                }
            }
        }
#pragma warning restore CA5394
    }

    [Fact]
    public void Operator_Overflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() => ByteSize.MaxValue + new ByteSize(1));
        Assert.Throws<OverflowException>(() => ByteSize.MinValue - new ByteSize(1));
        Assert.Throws<OverflowException>(() => ByteSize.MaxValue * 2);
    }

    [Fact]
    public void Operator_ScalesByAFactor()
    {
        Assert.Equal(3_000L, (ByteSize.FromKiloBytes(1) * 3).Value);
        Assert.Equal(3_000L, (3 * ByteSize.FromKiloBytes(1)).Value);
        Assert.Equal(500L, (ByteSize.FromKiloBytes(1) / 2).Value);
        Assert.Equal(3_000L, ByteSize.FromKiloBytes(1).Multiply(3).Value);
        Assert.Equal(500L, ByteSize.FromKiloBytes(1).Divide(2).Value);
    }

    [Theory]
    [InlineData(10L, null, "10B")]
    [InlineData(10L, "", "10B")]
    [InlineData(10L, "B", "10B")]
    [InlineData(1_000L, "kB", "1kB")]
    [InlineData(1_500L, "kB", "1.5kB")]
    [InlineData(1_500L, "kB2", "1.50kB")]
    [InlineData(1_024L, "kiB", "1kiB")]
    [InlineData(1_024L, "fi", "1kiB")]
    [InlineData(1_000_000L, "MB", "1MB")]
    [InlineData(1_000_000L, "", "1MB")]
    [InlineData(1_000_000L, "f", "1MB")]
    [InlineData(1_510_000L, "f1", "1.5MB")]
    [InlineData(1_510_000L, "", "1.51MB")]
    [InlineData(1_510_000L, "f2", "1.51MB")]
    [InlineData(1_000_000_000_000_000L, "PB", "1PB")]
    [InlineData(1_000_000_000_000_000_000L, "EB", "1EB")]
    [InlineData(1_000_000_000_000_000_000L, "", "1EB")]
    [InlineData(1_152_921_504_606_846_976L, "EiB", "1EiB")]
    [InlineData(1_152_921_504_606_846_976L, "gi", "1EiB")]
    public void TryFormat_Test(long length, string? format, string expectedValue)
    {
        var byteSize = new ByteSize(length);
        Span<char> destination = stackalloc char[100];
        var success = byteSize.TryFormat(destination, out var charsWritten, format, CultureInfo.InvariantCulture);

        Assert.True(success);
        var formattedValue = destination[..charsWritten].ToString();
        Assert.Equal(expectedValue, formattedValue);
    }

    [Fact]
    public void TryFormat_SmallBuffer_ReturnsFalse()
    {
        var byteSize = new ByteSize(1_000_000L);
        Span<char> destination = stackalloc char[2];
        var success = byteSize.TryFormat(destination, out var charsWritten, "", CultureInfo.InvariantCulture);

        Assert.False(success);
        Assert.Equal(0, charsWritten);
    }

    [Theory]
    [InlineData(9_007_199_254_740_993L, "9007199254740993B")]
    [InlineData(long.MaxValue, "9223372036854775807B")]
    [InlineData(long.MinValue, "-9223372036854775808B")]
    public void ToString_ByteUnit_IsExactAndRoundTrips(long value, string expected)
    {
        var size = new ByteSize(value);

        Assert.Equal(expected, size.ToString("B", CultureInfo.InvariantCulture));
        Assert.Equal(expected, size.ToString(ByteSizeUnit.Byte, CultureInfo.InvariantCulture));
        Assert.Equal(size, ByteSize.Parse(expected, CultureInfo.InvariantCulture));

        Span<char> chars = stackalloc char[64];
        Assert.True(size.TryFormat(chars, out var charsWritten, "B", CultureInfo.InvariantCulture));
        Assert.Equal(expected, chars[..charsWritten].ToString());

        Span<byte> bytes = stackalloc byte[64];
        Assert.True(size.TryFormat(bytes, out var bytesWritten, "B", CultureInfo.InvariantCulture));
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(bytes[..bytesWritten]));
    }

    [Fact]
    public void ToString_ByteUnit_HonorsTheNumericPrecision()
    {
        Assert.Equal("10.00B", new ByteSize(10).ToString("B2", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(3L)]
    [InlineData(-1L)]
    public void GetValue_UndefinedUnit_ThrowsArgumentOutOfRangeException(long unit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new ByteSize(10).GetValue((ByteSizeUnit)unit));
    }

    [Theory]
    [InlineData("1", 1L)]
    [InlineData("1b", 1L)]
    [InlineData("1B", 1L)]
    [InlineData("1 B", 1L)]
    [InlineData("1 KB", 1000L)]
    [InlineData("1 kiB", 1024L)]
    [InlineData("1.5 kB", 1500L)]
    [InlineData("1PB", 1_000_000_000_000_000L)]
    [InlineData("1EB", 1_000_000_000_000_000_000L)]
    [InlineData("1eb", 1_000_000_000_000_000_000L)]
    [InlineData("1 EiB", 1_152_921_504_606_846_976L)]
    [InlineData("1PiB", 1_125_899_906_842_624L)]
    public void Parse_Span(string str, long expectedValue)
    {
        var actual = ByteSize.Parse(str.AsSpan(), CultureInfo.InvariantCulture);
        var parsed = ByteSize.TryParse(str.AsSpan(), CultureInfo.InvariantCulture, out var actualTry);

        Assert.Equal(expectedValue, actual.Value);
        Assert.Equal(expectedValue, actualTry.Value);
        Assert.True(parsed);
    }

    [Theory]
    [InlineData("1Bk")]
    [InlineData("1AB")]
    public void Parse_Span_Invalid(string str)
    {
        Assert.Throws<FormatException>(() => ByteSize.Parse(str.AsSpan(), CultureInfo.InvariantCulture));

        var parsed = ByteSize.TryParse(str.AsSpan(), CultureInfo.InvariantCulture, out var actualTry);
        Assert.False(parsed);
    }

    [Theory]
    [InlineData(10L, null, "10B")]
    [InlineData(10L, "", "10B")]
    [InlineData(10L, "B", "10B")]
    [InlineData(1_000L, "kB", "1kB")]
    [InlineData(1_500L, "kB", "1.5kB")]
    [InlineData(1_500L, "kB2", "1.50kB")]
    [InlineData(1_024L, "kiB", "1kiB")]
    [InlineData(1_024L, "fi", "1kiB")]
    [InlineData(1_000_000L, "MB", "1MB")]
    [InlineData(1_000_000L, "", "1MB")]
    [InlineData(1_000_000L, "f", "1MB")]
    [InlineData(1_510_000L, "f1", "1.5MB")]
    [InlineData(1_510_000L, "", "1.51MB")]
    [InlineData(1_510_000L, "f2", "1.51MB")]
    [InlineData(1_000_000_000_000_000L, "PB", "1PB")]
    [InlineData(1_000_000_000_000_000_000L, "EB", "1EB")]
    [InlineData(1_000_000_000_000_000_000L, "", "1EB")]
    [InlineData(1_152_921_504_606_846_976L, "EiB", "1EiB")]
    [InlineData(1_152_921_504_606_846_976L, "gi", "1EiB")]
    public void TryFormat_Utf8_Test(long length, string? format, string expectedValue)
    {
        var byteSize = new ByteSize(length);
        Span<byte> destination = stackalloc byte[100];
        var success = byteSize.TryFormat(destination, out var bytesWritten, format, CultureInfo.InvariantCulture);

        Assert.True(success);
        var formattedValue = System.Text.Encoding.UTF8.GetString(destination[..bytesWritten]);
        Assert.Equal(expectedValue, formattedValue);
    }

    [Fact]
    public void TryFormat_Utf8_SmallBuffer_ReturnsFalse()
    {
        var byteSize = new ByteSize(1_000_000L);
        Span<byte> destination = stackalloc byte[2];
        var success = byteSize.TryFormat(destination, out var bytesWritten, "", CultureInfo.InvariantCulture);

        Assert.False(success);
        Assert.Equal(0, bytesWritten);
    }

    [Theory]
    [InlineData("1", 1L)]
    [InlineData("1b", 1L)]
    [InlineData("1B", 1L)]
    [InlineData("1 B", 1L)]
    [InlineData("1 KB", 1000L)]
    [InlineData("1 kiB", 1024L)]
    [InlineData("1.5 kB", 1500L)]
    [InlineData("1PB", 1_000_000_000_000_000L)]
    [InlineData("1EB", 1_000_000_000_000_000_000L)]
    [InlineData("1eb", 1_000_000_000_000_000_000L)]
    [InlineData("1 EiB", 1_152_921_504_606_846_976L)]
    [InlineData("1PiB", 1_125_899_906_842_624L)]
    public void Parse_Utf8(string str, long expectedValue)
    {
        var utf8Bytes = System.Text.Encoding.UTF8.GetBytes(str);
        var actual = ByteSize.Parse(utf8Bytes.AsSpan());
        var parsed = ByteSize.TryParse(utf8Bytes.AsSpan(), out var actualTry);

        Assert.Equal(expectedValue, actual.Value);
        Assert.Equal(expectedValue, actualTry.Value);
        Assert.True(parsed);
    }

    [Theory]
    [InlineData("1Bk")]
    [InlineData("1AB")]
    public void Parse_Utf8_Invalid(string str)
    {
        var utf8Bytes = System.Text.Encoding.UTF8.GetBytes(str);
        Assert.Throws<FormatException>(() => ByteSize.Parse(utf8Bytes.AsSpan()));

        var parsed = ByteSize.TryParse(utf8Bytes.AsSpan(), out var actualTry);
        Assert.False(parsed);
    }

    [Fact]
    public void ToString_RoundTripsThroughParse_ForEveryUnit()
    {
        foreach (var unit in Enum.GetValues<ByteSizeUnit>())
        {
            var size = new ByteSize((long)unit);
            var formatted = size.ToString(unit, CultureInfo.InvariantCulture);

            Assert.Equal(size, ByteSize.Parse(formatted, CultureInfo.InvariantCulture));
            Assert.Equal(size, ByteSize.Parse(formatted.AsSpan(), CultureInfo.InvariantCulture));
            Assert.Equal(size, ByteSize.Parse(System.Text.Encoding.UTF8.GetBytes(formatted).AsSpan()));
        }
    }

    [Theory]
    [InlineData("99999999999PB")]
    [InlineData("10000EB")]
    [InlineData("9223372036854775808B")]
    [InlineData("-99999999999999999999B")]
    [InlineData("1e30MB")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryParse_ValueDoesNotFitInLong_ReturnsFalse(string str)
    {
        Assert.False(ByteSize.TryParse(str, CultureInfo.InvariantCulture, out _));
        Assert.False(ByteSize.TryParse(str.AsSpan(), CultureInfo.InvariantCulture, out _));
        Assert.False(ByteSize.TryParse(System.Text.Encoding.UTF8.GetBytes(str).AsSpan(), out _));

        Assert.Throws<FormatException>(() => ByteSize.Parse(str, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("9223372036854775807B", long.MaxValue)]
    [InlineData("-9223372036854775808B", long.MinValue)]
    [InlineData("9223PB", 9_223_000_000_000_000_000L)]
    public void TryParse_ValueAtTheEdgeOfLong_StillSucceeds(string str, long expected)
    {
        Assert.True(ByteSize.TryParse(str, CultureInfo.InvariantCulture, out var result));
        Assert.Equal(expected, result.Value);
    }

    private static readonly ByteSizeUnit[] AllUnits = Enum.GetValues<ByteSizeUnit>();

    private static NumberFormatInfo CreateCustomNumberFormat() => new() { NumberDecimalSeparator = ",", NegativeSign = "\u2212" };

    private static bool TryParseUtf8<T>(ReadOnlySpan<byte> text, IFormatProvider? provider, [MaybeNullWhen(false)] out T value)
        where T : IUtf8SpanParsable<T>
        => T.TryParse(text, provider, out value);

    private static T ParseUtf8<T>(ReadOnlySpan<byte> text, IFormatProvider? provider)
        where T : IUtf8SpanParsable<T>
        => T.Parse(text, provider);

    private static void AssertParseWithProvider(string text, IFormatProvider provider, long expected)
    {
        var utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        Assert.Equal(expected, ByteSize.Parse(text, provider).Value);
        Assert.Equal(expected, ByteSize.Parse(text.AsSpan(), provider).Value);
        Assert.Equal(expected, ParseUtf8<ByteSize>(utf8, provider).Value);
        Assert.True(TryParseUtf8<ByteSize>(utf8, provider, out var value));
        Assert.Equal(expected, value.Value);
    }

    private static void AssertParse(string text, long expected)
    {
        Assert.Equal(expected, ByteSize.Parse(text, CultureInfo.InvariantCulture).Value);
        Assert.Equal(expected, ByteSize.Parse(System.Text.Encoding.UTF8.GetBytes(text)).Value);
    }

    [Theory]
    [InlineData(long.MaxValue, "", "9.223372036854775807EB")]
    [InlineData(long.MinValue, "", "-9.223372036854775808EB")]
    [InlineData(long.MaxValue - 1, "", "9.223372036854775806EB")]
    [InlineData(9_007_199_254_740_993L, "", "9.007199254740993PB")]
    [InlineData(long.MaxValue, "kB", "9223372036854775.807kB")]
    [InlineData(long.MaxValue, "kB3", "9223372036854775.807kB")]
    [InlineData(long.MaxValue, "gi", "7.9999999999999999992EiB")]
    [InlineData(long.MinValue, "kiB", "-9007199254740992kiB")]
    public void ToString_LargeValue_RoundTrips(long value, string format, string expected)
    {
        Assert.Equal(expected, new ByteSize(value).ToString(format, CultureInfo.InvariantCulture));
        AssertParse(expected, value);
    }

    [Theory]
    [InlineData("MB2")]
    [InlineData("GiB0")]
    [InlineData("gi3")]
    [InlineData("MB002")]
    [InlineData("B100")] // Longer than the buffer of ToString
    [InlineData("MB200")]
    public void ToString_Precision_IsTheSameAsTryFormat(string format)
    {
        Span<char> chars = stackalloc char[256];
        Span<byte> bytes = stackalloc byte[256];
        foreach (var value in new[] { 0, 1_234_567_890, -1_234_567_890, long.MinValue, long.MaxValue })
        {
            var size = new ByteSize(value);
            var text = size.ToString(format, CultureInfo.InvariantCulture);

            Assert.True(size.TryFormat(chars, out var charsWritten, format, CultureInfo.InvariantCulture));
            Assert.Equal(text, chars[..charsWritten].ToString());

            Assert.True(size.TryFormat(bytes, out var bytesWritten, format, CultureInfo.InvariantCulture));
            Assert.Equal(text, System.Text.Encoding.UTF8.GetString(bytes[..bytesWritten]));
        }
    }

    [Fact]
    public void ToString_LargePrecision()
    {
        // 64 chars is the size of the buffer of ToString
        for (var precision = 50; precision <= 200; precision++)
        {
            var text = new ByteSize(1_500_000).ToString("MB" + precision.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            Assert.Equal("1.5" + new string('0', precision - 1) + "MB", text);
        }
    }

    [Theory]
    [InlineData("MB1000000000")] // More than the maximum precision of a number
    [InlineData("MB2147483647")]
    [InlineData("MB2147483648")]
    public void ToString_PrecisionTooLarge_ThrowsFormatException(string format)
    {
        Assert.Throws<FormatException>(() => new ByteSize(10).ToString(format, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ToString_EveryUnit_RoundTrips()
    {
        var values = new List<long> { 0, 1, 249, 999, 1001, long.MaxValue, long.MinValue, long.MaxValue - 1, long.MinValue + 1 };
        foreach (var boundary in Enumerable.Range(0, 62).Select(n => 1L << n).Concat([1_000_000_000_000_000L, 1L << 62]).Concat(AllUnits.Select(unit => (long)unit)))
        {
            for (var delta = -3; delta <= 3; delta++)
            {
                values.Add(boundary + delta);
                values.Add(-boundary + delta);
            }
        }

#pragma warning disable CA5394 // The values do not need to be secure
        var random = new Random(42);
        for (var i = 0; i < 2_000; i++)
        {
            values.Add(random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64));
        }
#pragma warning restore CA5394

        Span<char> chars = stackalloc char[64];
        Span<byte> bytes = stackalloc byte[64];
        var formats = AllUnits.Select(unit => new ByteSize((long)unit).ToString(unit, CultureInfo.InvariantCulture)[1..]).Concat(["g", "gi"]).ToArray();
        foreach (var provider in new IFormatProvider[] { CultureInfo.InvariantCulture, CreateCustomNumberFormat() })
        {
            foreach (var value in values)
            {
                var size = new ByteSize(value);
                foreach (var format in formats)
                {
                    var text = size.ToString(format, provider);
                    Assert.Equal(size, ByteSize.Parse(text, provider));

                    Assert.True(size.TryFormat(chars, out var charsWritten, format, provider));
                    Assert.Equal(text, chars[..charsWritten].ToString());

                    Assert.True(size.TryFormat(bytes, out var bytesWritten, format, provider));
                    Assert.Equal(text, System.Text.Encoding.UTF8.GetString(bytes[..bytesWritten]));
                    Assert.Equal(size, ParseUtf8<ByteSize>(bytes[..bytesWritten], provider));
                }
            }
        }
    }

    [Theory]
    [InlineData("0.000249MB", 249L)]
    [InlineData("0.000249999MB", 249L)]
    [InlineData("-0.000249999MB", -249L)]
    [InlineData("1.9B", 1L)]
    [InlineData("0.9999999999999999999999kB", 999L)]
    [InlineData("2.49e-4MB", 249L)]
    [InlineData("2.49E+2", 249L)]
    [InlineData("0.0249e+4 B", 249L)]
    [InlineData("249e-6MB", 249L)]
    [InlineData(".5kB", 500L)]
    [InlineData("+1.5kB", 1500L)]
    [InlineData("5.kB", 5000L)]
    [InlineData("0e99999999999B", 0L)]
    [InlineData("1e-99999999999EB", 0L)]
    [InlineData("1e-18EB", 1L)]
    [InlineData("1e-19EB", 0L)]
    [InlineData("1.0000009536743164MiB", 1_048_577L)]
    [InlineData("9223372036854775807.5B", long.MaxValue)]
    [InlineData("-9223372036854775808.5B", long.MinValue)]
    public void Parse_DecimalNumber_IsExactAndTruncatesFractionsOfBytes(string text, long expected) => AssertParse(text, expected);

    [Theory]
    [InlineData("9.223372036854775808EB")]
    [InlineData("-9.223372036854775809EB")]
    [InlineData("8.0EiB")]
    [InlineData("1e99999999999B")]
    public void TryParse_DecimalNumberOutOfRange_ReturnsFalse(string text)
    {
        Assert.False(ByteSize.TryParse(text, CultureInfo.InvariantCulture, out _));
        Assert.False(ByteSize.TryParse(System.Text.Encoding.UTF8.GetBytes(text), out _));
    }

    [Fact]
    public void Parse_LongText()
    {
        AssertParse("1." + new string('9', 10_000) + "kB", 1_999);
        AssertParse(new string(' ', 10_000) + "0." + new string('0', 1_000) + "15e1001kB", 1_500);
        AssertParse("1" + new string('0', 1_000) + "e-1000kB", 1_000);
    }

    [Fact]
    public void Parse_LeadingAndTrailingWhitespace_IsTheSameInUtf8()
    {
        for (var i = 0; i <= char.MaxValue; i++)
        {
            var c = (char)i;
            if (char.IsWhiteSpace(c))
            {
                AssertParse(c + "1.5MB" + c, 1_500_000);
            }
        }

        AssertParse("\r\n\t \u00A0\u30001.5MB\u2028\u0085\v\f\r\n", 1_500_000);
    }

    [Fact]
    public void Parse_Utf8_WhitespaceBeforeTheUnit_IsTheSameAsUtf16()
    {
        AssertParse("1.5\v\fMB", 1_500_000);
        Assert.False(ByteSize.TryParse("1.5\u00A0MB", CultureInfo.InvariantCulture, out _));
        Assert.False(ByteSize.TryParse("1.5\u00A0MB"u8, out _));
    }

    [Fact]
    public void TryParse_Utf8_InvalidUtf8_ReturnsFalse()
    {
        Assert.False(ByteSize.TryParse([0xFF, (byte)'1', (byte)'B'], out _));
        Assert.False(ByteSize.TryParse([(byte)'1', (byte)'B', 0xC2], out _));
    }

    [Fact]
    public void Parse_Utf8_UsesTheFormatProvider()
    {
        var provider = CreateCustomNumberFormat();
        Assert.True(TryParseUtf8<ByteSize>("\u22121,5MB"u8, provider, out var value));
        Assert.Equal(-1_500_000, value.Value);
        Assert.Equal(-1_500_000, ParseUtf8<ByteSize>("\u22121,5MB"u8, provider).Value);
        Assert.Equal(249, ParseUtf8<ByteSize>("2,49e\u22124MB"u8, provider).Value);

        Assert.False(TryParseUtf8<ByteSize>("1.5MB"u8, provider, out _));
        Assert.Throws<FormatException>(() => ParseUtf8<ByteSize>("1.5MB"u8, provider));
        Assert.False(TryParseUtf8<ByteSize>("1,5MB"u8, CultureInfo.InvariantCulture, out _));

        // The overloads without provider use the invariant culture
        Assert.False(ByteSize.TryParse("1,5MB"u8, out _));
    }

    [Theory]
    [InlineData("p11.5kB", 1_500L)]
    [InlineData("m21.5kB", -1_500L)]
    [InlineData("1.5kB", 1_500L)]
    [InlineData("p11kB", 1_000L)]
    [InlineData("m21kB", -1_000L)]
    [InlineData("p1.5kB", 500L)]
    [InlineData("m2.5kB", -500L)]
    [InlineData("1ep13B", 1_000L)]
    [InlineData("1em23kB", 1L)]
    [InlineData("p11.5Ep13kB", 1_500_000L)]
    [InlineData("m21500em23kB", -1_500L)]
    [InlineData("0em299999999999B", 0L)]
    [InlineData("m21.5kiB", -1_536L)]
    [InlineData("m27.5EiB", -8_646_911_284_551_352_320L)]
    public void Parse_SignsContainingDigits(string text, long expected)
    {
        AssertParseWithProvider(text, new NumberFormatInfo { PositiveSign = "p1", NegativeSign = "m2" }, expected);
    }

    [Fact]
    public void Parse_CustomNumberFormat_IsTheSameAsDouble()
    {
        // The sign contains the decimal separator
        AssertParseWithProvider("n.1.5kB", new NumberFormatInfo { NegativeSign = "n." }, -1_500);
        AssertParseWithProvider("1500en.3kB", new NumberFormatInfo { NegativeSign = "n." }, 1_500);

        // .NET accepts the hyphen when the negative sign is another dash
        AssertParseWithProvider("-1.5kB", new NumberFormatInfo { NegativeSign = "\u2212" }, -1_500);
        AssertParseWithProvider("1500e-3kB", new NumberFormatInfo { NegativeSign = "\u2212" }, 1_500);

        // .NET accepts white spaces after the sign for this pattern
        AssertParseWithProvider("- 1.5kB", new NumberFormatInfo { NumberNegativePattern = 2 }, -1_500);
        AssertParseWithProvider("m2 1.5kB", new NumberFormatInfo { NegativeSign = "m2", NumberNegativePattern = 2 }, -1_500);

        // .NET accepts a space instead of a no-break space
        AssertParseWithProvider("1 5kB", new NumberFormatInfo { NumberDecimalSeparator = "\u00A0" }, 1_500);
        AssertParseWithProvider("1\u00A05kB", new NumberFormatInfo { NumberDecimalSeparator = "\u00A0" }, 1_500);
        AssertParseWithProvider("m 21.5kB", new NumberFormatInfo { NegativeSign = "m\u202F2" }, -1_500);

        AssertParseWithProvider("1.5kB", new NumberFormatInfo { PositiveSign = "", NegativeSign = "" }, 1_500);
        AssertParseWithProvider("1.5e3B", new NumberFormatInfo { PositiveSign = "", NegativeSign = "" }, 1_500);
    }
}
