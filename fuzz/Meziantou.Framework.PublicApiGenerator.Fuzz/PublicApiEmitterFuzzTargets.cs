using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.PublicApiGenerator.Fuzz;

/// <summary>
/// The text processing of the generated files gives the same results as the straightforward implementations it replaced:
/// <list type="bullet">
/// <item>Indenting a text gives the text of the implementation based on <see cref="StringReader.ReadLine"/>, for every line ending.</item>
/// <item>A text-only <see cref="DeclarationWriter"/> gives the text of a writer that keeps the segments, for any sequence of writes, nested writers and indentations.</item>
/// </list>
/// </summary>
public static class PublicApiEmitterFuzzTargets
{
    private static readonly string[] TextTokens = ["\n", "\r\n", "\r", " ", "    ", "\u2028", "public class "];

    private static readonly string[] WriterTokens =
    [
        "", " ", "int", "System.", "Demo", "{", "}", ";", "\n", "\r\n", "a\nb", "a\rb", "\"text\"", "'c'", "    ", "x",
    ];

    [FuzzTarget("publicapi-emitter-text")]
    [FuzzSeedSource(nameof(GetEmitterTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void EmitterText(ReadOnlySpan<byte> data)
    {
        var source = Encoding.UTF8.GetString(data);
        foreach (var newLine in (ReadOnlySpan<string>)["\n", "\r\n", "\r"])
        {
            for (var indentationLevel = 0; indentationLevel <= 2; indentationLevel++)
            {
                var actual = new StringBuilder();
                PublicApiEmitter.AppendIndented(actual, source, indentationLevel, newLine);
                FuzzAssert.Equal(ReferenceAppendIndented(source, indentationLevel, newLine), actual.ToString(), $"The text indented with {FuzzAssert.Format(newLine)} differs from the reference implementation");
            }
        }
    }

    // Each byte is an operation, applied to a writer that keeps the segments and to a text-only writer
    [FuzzTarget("publicapi-declaration-writer")]
    [FuzzSeedSource(nameof(GetDeclarationWriterSeeds))]
    internal static void DeclarationWriterText(ReadOnlySpan<byte> data)
    {
        var newLine = data.Length > 0 && data[0] % 2 == 1 ? "\r\n" : "\n";
        var writers = new List<(DeclarationWriter Segments, DeclarationWriter Text)>
        {
            (new DeclarationWriter(newLine), new DeclarationWriter(newLine, textOnly: true)),
        };

        foreach (var value in data)
        {
            var (segments, text) = writers[^1];
            var argument = value >> 3;
            switch (value & 7)
            {
                case 0:
                    segments.Text(WriterTokens[argument % WriterTokens.Length]);
                    text.Text(WriterTokens[argument % WriterTokens.Length]);
                    break;

                case 1:
                    segments.Keyword(WriterTokens[argument % WriterTokens.Length]);
                    text.Keyword(WriterTokens[argument % WriterTokens.Length]);
                    break;

                case 2:
                    segments.WriteLine();
                    text.WriteLine();
                    break;

                case 3:
                    segments.Indentation = argument % 4;
                    text.Indentation = argument % 4;
                    break;

                case 4:
                    writers.Add((segments.CreateWriter(), text.CreateWriter()));
                    break;

                // A writer that keeps the segments, written to a text-only writer (e.g. the parameters formatted for the public formatter)
                case 5:
                    writers.Add((new DeclarationWriter(newLine), new DeclarationWriter(newLine)));
                    break;

                case 6:
                    if (writers.Count > 1)
                    {
                        writers.RemoveAt(writers.Count - 1);
                        writers[^1].Segments.Write(segments);
                        writers[^1].Text.Write(text);
                    }

                    break;

                default:
                    var character = "{}; \nx\"t"[argument % 8];
                    FuzzAssert.Equal(segments.EndsWith(character), text.EndsWith(character), $"EndsWith({FuzzAssert.Format(character.ToString())}) differs");
                    FuzzAssert.Equal(segments.ContainsText(character), text.ContainsText(character), $"ContainsText({FuzzAssert.Format(character.ToString())}) differs");

                    // EndsWith(char, position) only considers what was written after the position
                    // The writers pushed by case 5 keep the segments: their position is a number of segments
                    if (text.IsTextOnly)
                    {
                        FuzzAssert.Equal(text.GetText().Length, text.Position, "The position of a text-only writer is not its length");
                    }

                    FuzzAssert.Equal(segments.EndsWith(character), segments.EndsWith(character, 0), $"EndsWith({FuzzAssert.Format(character.ToString())}, 0) differs from EndsWith of the writer that keeps the segments");
                    FuzzAssert.Equal(text.EndsWith(character), text.EndsWith(character, 0), $"EndsWith({FuzzAssert.Format(character.ToString())}, 0) differs from EndsWith of the text-only writer");
                    FuzzAssert.False(segments.EndsWith(character, segments.Position), "EndsWith is true although nothing was written after the position");
                    FuzzAssert.False(text.EndsWith(character, text.Position), "EndsWith is true although nothing was written after the position");
                    break;
            }

            AssertSameText(writers[^1].Segments, writers[^1].Text);
        }

        while (writers.Count > 1)
        {
            var (segments, text) = writers[^1];
            writers.RemoveAt(writers.Count - 1);
            writers[^1].Segments.Write(segments);
            writers[^1].Text.Write(text);
            AssertSameText(writers[^1].Segments, writers[^1].Text);
        }
    }

    private static void AssertSameText(DeclarationWriter segments, DeclarationWriter text)
    {
        FuzzAssert.Equal(segments.GetText(), text.GetText(), "The text-only writer gives another text");
        FuzzAssert.Equal(segments.IsEmpty, text.IsEmpty, "IsEmpty differs");
    }

    private static string ReferenceAppendIndented(string text, int indentationLevel, string newLine)
    {
        var sb = new StringBuilder();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                sb.Append(' ', indentationLevel * 4);
            }

            sb.Append(line).Append(newLine);
        }

        return sb.ToString();
    }

    /// <summary>Sources like the generated ones, with every kind of line break.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetEmitterTextSeeds()
    {
        yield return FuzzSeed.FromText("type", "public sealed class Demo : System.IDisposable\n{\n    public string Name { get => throw null; }\n\n    public void Dispose() { }\n}\n");
        yield return FuzzSeed.FromText("line-breaks", "line1\r\n\r\nline2\rline3\n\nline4\r");
        yield return FuzzSeed.FromText("no-line-break", "public class Demo");
        yield return FuzzSeed.FromText("empty", "");
    }

    /// <summary>Operation sequences: writes, line breaks, indentations, nested writers written back with another indentation, and queries.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetDeclarationWriterSeeds()
    {
        yield return FuzzSeed.FromText("lines", "\u0010\u0002\u0018\u0002\u0002\u0050\u0007\u000F");
        yield return FuzzSeed.FromText("nested-indented", "\u0001\u000B\u0004\u0020\u0002\u0028\u0002\u0002\u0030\u0006\u0002\u0017\u0006");
        yield return FuzzSeed.FromText("nested-segments", "\u0005\u0013\u0040\u0002\u0058\u0006\u0007\u002F\u0004\u0004\u0048\u0002");
        yield return FuzzSeed.FromText("crlf-multiline-tokens", "\u0001\u0050\u0058\u0002\u0004\u000B\u0060\u0068\u0006\u0037");
    }
}
