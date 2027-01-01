namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Receives the rows of a frame while its groups are decoded (<see cref="JpegXlRowDecoder"/>).</summary>
internal interface IJpegXlRowOutput
{
    /// <summary>Gets the number of bytes of the working memory that <see cref="WriteRow"/> needs.</summary>
    int ScratchLength { get; }

    /// <summary>Starts the frame, once everything that precedes its groups is read, then calls <paramref name="decodeRows"/>, which writes every row.</summary>
    /// <param name="patches">The patches of the frame, which are blended onto its rows, or <see langword="null"/>.</param>
    /// <param name="decodeRows">Writes every row.</param>
    void Write(JpegXlPatchDictionary? patches, Action decodeRows);

    /// <summary>Converts and stores a row. Several threads may write different rows at the same time, in any order.</summary>
    /// <param name="y">The row index.</param>
    /// <param name="first">The samples of the first channel (X or Cb), before the color transform; they may be overwritten.</param>
    /// <param name="second">The samples of the second channel (Y).</param>
    /// <param name="third">The samples of the third channel (B or Cr).</param>
    /// <param name="scratch">Working memory of <see cref="ScratchLength"/> bytes.</param>
    void WriteRow(int y, Span<float> first, Span<float> second, Span<float> third, Span<byte> scratch);
}
