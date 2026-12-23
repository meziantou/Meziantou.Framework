using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.TaggedValues.Analyzer.Fuzz;

/// <summary>
/// Mutates the C# source of <c>taggedvalues-analyzer</c> at the level of its tokens: tokens removed, duplicated, swapped, replaced with another
/// one of the source, and trivia (comments, line breaks, directives, no space at all) and attributes inserted between two tokens. The result
/// often compiles, or nearly does, as the code of an editor.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
public sealed class SourceMutator : IFuzzMutator
{
    // The options come first
    private const int HeaderLength = 1;

    private static readonly string[] InsertedTexts =
    [
        "", " ", "\n", "/* a */", " /* b */ ", "// c\n", "\n// d\n", "/* ValueTag=OrderId */", "/* ValueTag= */", "\n#region R\n", "\n#endregion\n", "\n#if true\n", "\n#endif\n", "\n/// <summary>e</summary>\n",
        "[ValueTag(\"OrderId\")]", "[ValueTag(\"ProjectId\")] ", "[ValueTag(\"\")]", "[Obsolete]", "[Obsolete, ValueTag(\"\")]", "[ValueTag(\"\"), Obsolete]", "[return: ValueTag(\"OrderId\")]", "[ValueTag(Key = \"OrderId\")]",
    ];

    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        if (size <= HeaderLength)
            return size;

        if (random.Next(20) is 0)
        {
            data[0] = (byte)random.Next(256);
        }

        var tokens = Split(data[HeaderLength..size]);
        var count = 1 + random.Next(random.Next(100) < 70 ? 2 : 5);
        for (var i = 0; i < count && tokens.Count > 0; i++)
        {
            MutateTokens(tokens, random);
        }

        var result = FuzzText.Encode(string.Concat(tokens));
        if (HeaderLength + result.Length > maxSize)
            return size;

        result.CopyTo(data[HeaderLength..]);
        return HeaderLength + result.Length;
    }

    /// <summary>Adds the types of the second source to the first one.</summary>
    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        if (data1.Length <= HeaderLength || data2.Length <= HeaderLength || data1.Length + data2.Length > output.Length)
            return -1;

        data1.CopyTo(output);
        output[data1.Length] = (byte)'\n';
        data2[HeaderLength..].CopyTo(output[(data1.Length + 1)..]);
        return data1.Length + data2.Length;
    }

    private static List<string> Split(ReadOnlySpan<byte> data)
    {
        // Each token with its trivia, so the concatenation is the source
        return [.. SyntaxFactory.ParseTokens(FuzzText.Decode(data), options: TaggedValuesFuzzTargets.ParseOptions).Select(token => token.ToFullString())];
    }

    private static void MutateTokens(List<string> tokens, Random random)
    {
        var index = random.Next(tokens.Count);
        switch (random.Next(8))
        {
            case 0:
                tokens.RemoveAt(index);
                break;

            case 1:
                tokens.Insert(index, tokens[index]);
                break;

            case 2 when index + 1 < tokens.Count:
                (tokens[index], tokens[index + 1]) = (tokens[index + 1], tokens[index]);
                break;

            case 3:
                tokens[index] = tokens[random.Next(tokens.Count)];
                break;

            case 4:
                // return /* comment */ x to return/* comment */x
                tokens[index] = tokens[index].Trim();
                break;

            default:
                tokens.Insert(index, InsertedTexts[random.Next(InsertedTexts.Length)]);
                break;
        }
    }
}
