using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Fuzzing;

/// <summary>
/// A function that libFuzzer calls with each input it generates. The action catches the exceptions that the code under test
/// documents for invalid input and checks the properties of the result (<see cref="FuzzAssert"/>); any other exception is
/// a failure.
/// </summary>
public sealed class FuzzTarget
{
    public FuzzTarget(string name, FuzzTargetAction action)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(action);

        Name = name;
        Action = action;
    }

    /// <summary>Gets the name of the target, unique across all the fuzz projects (it names the corpus and the issues).</summary>
    public string Name { get; }

    public FuzzTargetAction Action { get; }

    /// <summary>Gets the inputs the corpus starts from. They must not fail.</summary>
    public Func<IEnumerable<FuzzSeed>> Seeds { get; init; } = static () => [];

    /// <summary>Gets the tokens libFuzzer inserts into the inputs (keywords, punctuation, magic numbers), written as <see cref="DictionaryEncoding"/> says.</summary>
    public IReadOnlyList<string> Dictionary { get; init; } = [];

    /// <summary>Gets how the tokens of <see cref="Dictionary"/> are written as bytes: UTF-8 (the default) or one byte per character.</summary>
    public FuzzDictionaryEncoding DictionaryEncoding { get; init; }

    /// <summary>Gets the token of a <see cref="FuzzDictionaryEncoding.Binary"/> dictionary that holds bytes: one character per byte.</summary>
    public static string BinaryToken(params ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>Gets the bytes of a token of the dictionary.</summary>
    /// <exception cref="ArgumentException">The encoding is <see cref="FuzzDictionaryEncoding.Binary"/> and the token has a character above <c>U+00FF</c>.</exception>
    public byte[] GetTokenBytes(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        if (DictionaryEncoding is FuzzDictionaryEncoding.Text)
            return FuzzText.Encode(token);

        var bytes = new byte[token.Length];
        for (var i = 0; i < token.Length; i++)
        {
            if (token[i] > 'ÿ')
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The binary token {FuzzText.Escape(token)} of the target '{Name}' has the character U+{(int)token[i]:X4}, which is not a byte."), nameof(token));

            bytes[i] = (byte)token[i];
        }

        return bytes;
    }

    public override string ToString() => Name;
}
