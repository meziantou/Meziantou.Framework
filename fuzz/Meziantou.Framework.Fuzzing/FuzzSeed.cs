namespace Meziantou.Framework.Fuzzing;

/// <summary>Creates the seeds that the members named by <c>[FuzzSeedSource]</c> return: the name of the input, shown when it fails, and its bytes.</summary>
public static class FuzzSeed
{
    /// <summary>Creates a seed from a text, encoded so that <see cref="FuzzText.Decode"/> and the <see cref="string"/> parameters of the targets return it unchanged.</summary>
    public static (string Name, byte[] Data) FromText(string name, string text) => (name, FuzzText.Encode(text));

    /// <summary>Creates a seed made of option bytes followed by a text (a target with <see cref="byte"/> parameters, then a <see cref="string"/>).</summary>
    public static (string Name, byte[] Data) FromText(string name, ReadOnlySpan<byte> prefix, string text) => (name, [.. prefix, .. FuzzText.Encode(text)]);
}
