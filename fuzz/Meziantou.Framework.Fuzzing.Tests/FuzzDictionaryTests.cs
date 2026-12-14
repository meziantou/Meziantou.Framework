namespace Meziantou.Framework.Fuzzing.Tests;

public sealed class FuzzDictionaryTests
{
    [Fact]
    public void BinaryWritesOneBytePerCharacter()
    {
        Assert.Equal([[0x00, (byte)'a', 0x7F, 0x80], [0xFF, 0xD8]], FuzzDictionary.Binary("\0a\u007F\u0080", FuzzDictionary.Bytes(0xFF, 0xD8)));
    }

    [Fact]
    public void BinaryRejectsCharactersAboveOneByte()
    {
        var exception = Assert.Throws<ArgumentException>(() => FuzzDictionary.Binary("a", "a\u0100"));
        Assert.Contains("U+0100", exception.Message, StringComparison.Ordinal);
    }
}
