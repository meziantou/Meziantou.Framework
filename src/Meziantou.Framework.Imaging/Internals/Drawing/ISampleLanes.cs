namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The operations of the kernels that blend 8-bit samples (<see cref="SampleBlendFunctions"/>), written once for vectors of any
/// width: samples in 16-bit lanes, and whole numbers up to 2^24, which single precision holds exactly, in 32-bit lanes.
/// </summary>
/// <typeparam name="TWords">The type of the vectors of 16-bit samples.</typeparam>
/// <typeparam name="TFloats">The type of the vectors of single-precision numbers, of the same width.</typeparam>
internal interface ISampleLanes<TWords, TFloats>
    where TWords : unmanaged
    where TFloats : unmanaged
{
    /// <summary>Gets the number of 16-bit lanes: the samples of a quarter as many pixels.</summary>
    static abstract int WordCount { get; }

    static abstract TWords LoadWords(ReadOnlySpan<ushort> source);

    static abstract void StoreWords(TWords value, Span<ushort> destination);

    /// <summary>A vector that repeats the four samples of a pixel.</summary>
    static abstract TWords CreatePixels(ulong pixel);

    static abstract TWords CreateWords(ushort value);

    static abstract TWords Add(TWords left, TWords right);

    static abstract TWords Subtract(TWords left, TWords right);

    static abstract TWords Multiply(TWords left, TWords right);

    static abstract TWords ShiftRight8(TWords value);

    static abstract TWords Min(TWords left, TWords right);

    static abstract TWords Max(TWords left, TWords right);

    static abstract TWords LessThanOrEqual(TWords left, TWords right);

    static abstract TWords And(TWords left, TWords right);

    static abstract TWords Select(TWords mask, TWords left, TWords right);

    static abstract bool AreEqual(TWords left, TWords right);

    /// <summary>Gets a value indicating whether the coverages of the pixels of two vectors of samples are all zero.</summary>
    static abstract bool AreZero(ReadOnlySpan<uint> coverage);

    /// <summary>
    /// Splits the samples of the pixels of two vectors in one vector per component. The order of the pixels in the vectors
    /// is unspecified: <see cref="JoinColors"/> brings them back.
    /// </summary>
    static abstract void SplitColors(TWords low, TWords high, out TFloats c0, out TFloats c1, out TFloats c2);

    /// <summary>The integer parts of three components, from 0 to 65535, as the samples of the pixels: the inverse of <see cref="SplitColors"/>, with a fourth sample of zero.</summary>
    static abstract void JoinColors(TFloats c0, TFloats c1, TFloats c2, out TWords low, out TWords high);

    static abstract TFloats CreateFloats(float value);

    static abstract TFloats Add(TFloats left, TFloats right);

    static abstract TFloats Subtract(TFloats left, TFloats right);

    static abstract TFloats Multiply(TFloats left, TFloats right);

    static abstract TFloats Divide(TFloats left, TFloats right);

    static abstract TFloats Sqrt(TFloats value);

    /// <summary>The smaller of the lanes; only used on numbers.</summary>
    static abstract TFloats Min(TFloats left, TFloats right);

    /// <summary>The larger of the lanes; only used on numbers.</summary>
    static abstract TFloats Max(TFloats left, TFloats right);

    static abstract TFloats LessThan(TFloats left, TFloats right);

    static abstract TFloats Select(TFloats mask, TFloats left, TFloats right);
}
