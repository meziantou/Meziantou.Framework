using System.Text;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

/// <summary>
/// Tests for the tokens of the syntax-level reader.
/// </summary>
public class TomlTests
{
    [Fact]
    public void TestTokens()
    {
        var input = @"# This is a comment
[table]
key = 1 # This is another comment
test.sub.key = ""yes""
[[array]]
hello = true
";
        var expected = """
                       Comment (1,1)-(1,19) "# This is a comment"
                       TableHeader (2,1)-(2,1) "["
                       PropertyName (2,2)-(2,6) "table"
                       PropertyName (3,1)-(3,3) "key"
                       Integer (3,7)-(3,7) "1"
                       Comment (3,9)-(3,33) "# This is another comment"
                       PropertyName (4,1)-(4,4) "test"
                       PropertyName (4,6)-(4,8) "sub"
                       PropertyName (4,10)-(4,12) "key"
                       String (4,16)-(4,20) "\"yes\""
                       ArrayOfTablesHeader (5,1)-(5,2) "[["
                       PropertyName (5,3)-(5,7) "array"
                       PropertyName (6,1)-(6,5) "hello"
                       Boolean (6,9)-(6,12) "true"

                       """;
        AssertTokens(expected, input);
    }

    [Fact]
    public void TestInlineArray()
    {
        var input = @"x = [1,
2,
3
]
";
        var expected = """
                       PropertyName (1,1)-(1,1) "x"
                       StartArray (1,5)-(1,5) "["
                       Integer (1,6)-(1,6) "1"
                       Integer (2,1)-(2,1) "2"
                       Integer (3,1)-(3,1) "3"
                       EndArray (4,1)-(4,1) "]"

                       """;
        AssertTokens(expected, input);
    }

    private static void AssertTokens(string expected, string input)
    {
        input = input.ReplaceLineEndings("\r\n");
        var utf8 = Encoding.UTF8.GetBytes(input);
        var reader = new Utf8TomlReader(utf8, new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow });
        var builder = new StringBuilder();
        while (reader.Read())
        {
            var start = (int)reader.BufferOffset + reader.TokenStartIndex;
            var text = Encoding.UTF8.GetString(reader.TokenSpan);
            builder.AppendLine($"{reader.TokenType} {GetPosition(start)}-{GetPosition(start + reader.TokenSpan.Length - 1)} {TomlFormatHelper.ToString(text, TomlPropertyDisplayKind.Default)}");
        }

        AssertHelper.AreEqualNormalizeNewLine(expected, builder.ToString(), true);

        string GetPosition(int offset)
        {
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < offset; i++)
            {
                if (utf8[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }
            }

            return $"({line},{offset - lineStart + 1})";
        }
    }


    [Theory]
    [InlineData("a\r\nb", TomlPropertyDisplayKind.StringMulti, "\"\"\"\na\\r\nb\"\"\"")]
    [InlineData("\r\n\u0001", TomlPropertyDisplayKind.StringMulti, "\"\"\"\n\\r\n\\u0001\"\"\"")]
    [InlineData("a\r\nb", TomlPropertyDisplayKind.Default, "\"a\\r\\nb\"")]
    public void TomlFormatHelper_String_WritesEachCharacterOnce(string value, TomlPropertyDisplayKind displayKind, string expected)
    {
        Assert.Equal(expected, TomlFormatHelper.ToString(value, displayKind));
    }

    [Fact]
    public void TomlFormatHelper_ValuesTomlCannotRepresent_Throw()
    {
        Assert.Throws<TomlException>(() => TomlFormatHelper.ToString("a\uD800b", TomlPropertyDisplayKind.Default));
        Assert.Throws<TomlException>(() => TomlFormatHelper.ToString(ulong.MaxValue, TomlPropertyDisplayKind.Default));
        Assert.Equal("9223372036854775807", TomlFormatHelper.ToString((ulong)long.MaxValue, TomlPropertyDisplayKind.Default));
    }
}
