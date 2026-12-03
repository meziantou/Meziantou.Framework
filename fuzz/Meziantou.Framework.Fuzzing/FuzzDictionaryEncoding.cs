namespace Meziantou.Framework.Fuzzing;

/// <summary>How the tokens of <see cref="FuzzTarget.Dictionary"/> are written as bytes.</summary>
public enum FuzzDictionaryEncoding
{
    /// <summary>
    /// UTF-8, with unpaired surrogates encoded as three bytes (<see cref="FuzzText.Encode"/>): the encoding of the targets
    /// that read a text (<see cref="FuzzText.Decode"/>). <c>"é"</c> is the two bytes <c>C3 A9</c>.
    /// </summary>
    Text,

    /// <summary>
    /// One byte per character, which must be at most <c>U+00FF</c> (ISO-8859-1): the encoding of the targets that read
    /// bytes (binary formats). <c>"ÿØ"</c> is the two bytes <c>FF D8</c>.
    /// </summary>
    Binary,
}
