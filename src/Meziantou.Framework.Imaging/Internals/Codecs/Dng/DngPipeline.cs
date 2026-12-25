namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The stages of the DNG processing model, as the DNG specification 1.7.1 orders them: the stored samples (stage 1) and
/// opcode list 1; the mapping to linear reference values of chapter 5 over the active area (stage 2) and opcode list 2;
/// the demosaicing (stage 3) and opcode list 3; the default crop and the color transform of chapter 6.
/// </summary>
/// <remarks>
/// <para>
/// Stage 2 (<see cref="DngLinearSource"/>): a stored value goes through the linearization table (a value past its end takes its last entry), then
/// <c>(value - black) / (white - maxBlack)</c>, where the black level of a pixel is the one of its position in the
/// repeating pattern of <c>BlackLevel</c> (whose origin is the top-left corner of the active area) plus
/// <c>BlackLevelDeltaH</c> of its column and <c>BlackLevelDeltaV</c> of its row, and <c>maxBlack</c> the largest black
/// level of its sample plane. The result is clipped to [0, 1], and each stage holds single-precision values computed in
/// double precision.
/// </para>
/// <para>
/// Stage 3, the demosaicing of a color filter array (<see cref="DngDemosaicSource"/>): the color of a pixel is its sample; another
/// color is the mean of the samples of that color in the smallest square window centered on the pixel (3x3, 5x5, ...)
/// that holds at least one of them inside the active area. For a Bayer pattern, this is the bilinear interpolation: the
/// mean of the two or four nearest samples of the color. Linear raw data is its own stage 3.
/// </para>
/// <para>
/// The stages compute their rows by bands, on demand (<see cref="DngRowSource"/>): an image of a camera takes 16 bytes per
/// pixel once rendered, so the stages must not be held whole beside it. Only the opcodes that need the whole image
/// (<see cref="DngOpcodeList.AddTo"/>) and interleaved fields hold one, of the samples of their stage.
/// </para>
/// </remarks>
internal static class DngPipeline
{
    /// <summary>Creates stage 1: the stored samples, once opcode list 1 is applied.</summary>
    /// <returns>The stage, which the caller disposes.</returns>
    public static DngRowSource CreateStage1(RandomAccessSource source, DngRawDescriptor raw, ImageCodecContext context)
    {
        DngRowSource stage = new DngStoredSource(source, raw, context);
        try
        {
            if (raw.RowInterleaveFactor != 1 || raw.ColumnInterleaveFactor != 1)
            {
                var image = DngSampleReader.Deinterleave(stage, raw, context);
                stage.Dispose();
                stage = new DngImageSource(context, image, ownsImage: true);
            }

            return raw.OpcodeLists[0]?.AddTo(stage, raw.IsFloatingPoint ? DngSampleValues.StoredFloats : DngSampleValues.StoredIntegers, context) ?? stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }

    /// <summary>Creates stage 2: the active area of stage 1 mapped to linear reference values, once opcode list 2 is applied.</summary>
    /// <param name="stage1">Stage 1, which the result owns.</param>
    /// <param name="raw">The description of the raw image.</param>
    /// <param name="context">The operation context.</param>
    /// <returns>The stage, which the caller disposes.</returns>
    public static DngRowSource CreateStage2(DngRowSource stage1, DngRawDescriptor raw, ImageCodecContext context)
    {
        var stage = stage1;
        try
        {
            stage = new DngLinearSource(stage1, raw, context);
            return raw.OpcodeLists[1]?.AddTo(stage, DngSampleValues.Linear, context) ?? stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }

    /// <summary>Creates stage 3: stage 2 once a color filter array is demosaiced (linear raw data is taken as it is) and opcode list 3 is applied.</summary>
    /// <param name="stage2">Stage 2, which the result owns.</param>
    /// <param name="raw">The description of the raw image.</param>
    /// <param name="context">The operation context.</param>
    /// <param name="chargeWork">Whether the work of the opcodes is charged: <see langword="false"/> when the stage is computed again.</param>
    /// <returns>The stage, which the caller disposes.</returns>
    public static DngRowSource CreateStage3(DngRowSource stage2, DngRawDescriptor raw, ImageCodecContext context, bool chargeWork = true)
    {
        var stage = stage2;
        try
        {
            if (raw.IsCfa)
            {
                stage = new DngDemosaicSource(stage2, raw, context);
            }

            return raw.OpcodeLists[2]?.AddTo(stage, DngSampleValues.Linear, context, chargeWork) ?? stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }
}
